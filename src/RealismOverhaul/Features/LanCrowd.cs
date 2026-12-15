using HarmonyLib;
using UnityEngine;
using Random = System.Random;

namespace RealismOverhaul.Features;

/// A live crowd while you watch a LAN match (ADR 0008).
///
/// The sounds are CC0 recordings that tools/crowd/fetch_crowd.py puts in
/// plugins/RealismOverhaul/crowd/&lt;kind&gt;/ (ambience, cheer, roar, applause, ooh, tension); nothing
/// plays when the folder is missing. The match scene is read every frame (SimManager.Update): how
/// many are alive on each side, the bomb, the round's end (SimulationMod.RoundFinished) and the
/// round's kills and clutches (MatchStatsRecorder). From that:
///
/// - a bed of arena ambience always plays, two recordings crossfading from random points, louder
///   as the match gets tense (close score, match point, overtime) and with the event's size;
/// - kills swell the bed, a multi-kill gets a cheer, a planted bomb an "ooh";
/// - a clutch (one man left against two or more) brings in a tension layer, every kill he makes a
///   louder reaction, and winning it a roar followed by applause;
/// - the end of each round gets a cheer, louder for the home team (HomeAdvantage) and at the big
///   moments, polite applause for the visitors.
///
/// It never repeats itself: each kind is drawn from a shuffled bag that avoids the last ones played,
/// with random pitch, volume and delay, sometimes two clips layered. Its volume follows the game's
/// effects volume (it plays through the scene's effects mixer) and Tuning/CrowdVolume.
public static class LanCrowd
{
    internal static string Folder => Path.Combine(BepInEx.Paths.PluginPath, "RealismOverhaul", "crowd");
    internal static readonly string[] KindNames = { "ambience", "cheer", "roar", "applause", "ooh", "tension" };

    /// The crowd of a match, for Counter-Strike: Source (CsSource): none unless it is a LAN; its
    /// size by the event's tier (with Tuning/CrowdVolume) and the home team, if any.
    internal static (bool Lan, float Size, string? Home) For(DataMatch match)
    {
        try
        {
            var tournament = string.IsNullOrEmpty(match.TournamentId) ? null : DataTournaments.Get(match.TournamentId);
            if (tournament == null || !tournament.IsLan || match.Type == TypeMatch.TRAINING) return (false, 0f, null);
            var size = tournament.Tier switch
            {
                TournamentType.Major => 1f, TournamentType.T1 => 0.85f, TournamentType.T2 => 0.7f,
                TournamentType.T3 => 0.55f, _ => 0.45f,
            } * Plugin.Flags.CrowdVolume.Value;
            var home = SafeHome(match, match.Team1Id) ? match.Team1Id : SafeHome(match, match.Team2Id) ? match.Team2Id : null;
            return (true, size, home);
        }
        catch { return (false, 0f, null); }
    }
    static readonly string[] Kinds = KindNames;

    static readonly Random Rng = new();
    static readonly Dictionary<string, List<string>> _files = new();
    static readonly Dictionary<string, Queue<string>> _recent = new();
    static readonly Dictionary<string, AudioClip> _clips = new();
    static readonly Dictionary<string, float> _lastPlayed = new();

    static SimulationMod? _mod;
    static bool _active;
    static float _base = 1f;      // event size: Major louder than a T4 LAN
    static bool _homeIsTeam1, _homeIsTeam2;
    static string _team1Id = "";

    static GameObject? _go;
    static AudioSource[] _bed = Array.Empty<AudioSource>();
    static int _bedNow;
    static AudioSource? _tension;
    static AudioSource[] _shots = Array.Empty<AudioSource>();

    static float _intensity;      // 0..1, decays: how loud the bed is
    static int _aliveA = -1, _aliveD = -1;
    static bool _bomb, _clutch;
    static TeamSide _clutchSide;
    static int _killsA, _killsD;  // kills made by the attack / defence this round
    static float _lastKillA, _lastKillD;
    static int _burstA, _burstD;  // kills by one side in a short burst
    static float _roundEndAt = -1f;
    static bool _attackWon;
    static int _roundMaxKills;    // most kills by one player this round (from the recorder)

    public static void Apply(Harmony harmony)
    {
        foreach (var k in Kinds)
        {
            var dir = Path.Combine(Folder, k);
            _files[k] = Directory.Exists(dir) ? Directory.GetFiles(dir, "*.wav").ToList() : new List<string>();
        }
        var total = _files.Values.Sum(l => l.Count);
        if (total == 0)
        {
            Plugin.Log.LogInfo($"[LanCrowd] no crowd sounds in {Folder} (run tools/crowd/fetch_crowd.py): the crowd stays silent");
            return;
        }
        Plugin.Log.LogInfo($"[LanCrowd] {total} crowd sounds: " + string.Join(", ", Kinds.Select(k => $"{k} {_files[k].Count}")));
        harmony.PatchAll(typeof(LanCrowd));
    }

    // --- scene lifetime ---

    [HarmonyPatch(typeof(SimulationMod), nameof(SimulationMod.StartSimulation)), HarmonyPostfix]
    static void SceneStarts(SimulationMod __instance)
    {
        try
        {
            Stop();
            var match = GlobalValues.CurrentMatch;
            var tournament = match == null || string.IsNullOrEmpty(match.TournamentId) ? null : DataTournaments.Get(match.TournamentId);
            if (match == null || tournament == null || !tournament.IsLan || match.Type == TypeMatch.TRAINING) return;
            _mod = __instance;
            _base = tournament.Tier switch
            {
                TournamentType.Major => 1f, TournamentType.T1 => 0.85f, TournamentType.T2 => 0.7f,
                TournamentType.T3 => 0.55f, _ => 0.45f,
            } * Plugin.Flags.CrowdVolume.Value;
            _team1Id = match.Team1Id ?? "";
            _homeIsTeam1 = SafeHome(match, match.Team1Id);
            _homeIsTeam2 = SafeHome(match, match.Team2Id);
            Build(__instance);
            _active = true;
            Plugin.Log.LogInfo($"[LanCrowd] LAN crowd on: {tournament.Name} ({tournament.Tier}), home: " +
                               (_homeIsTeam1 ? match.Team1?.Name : _homeIsTeam2 ? match.Team2?.Name : "none"));
        }
        catch (Exception e) { Plugin.Log.LogError($"[LanCrowd] start: {e}"); Stop(); }
    }

    static bool SafeHome(DataMatch m, string? teamId)
    {
        try { return !string.IsNullOrEmpty(teamId) && HomeAdvantage.IsActive(m, teamId); }
        catch { return false; }
    }

    [HarmonyPatch(typeof(SimulationMod), nameof(SimulationMod.OnDisable)), HarmonyPostfix]
    static void SceneEnds() => Stop();

    static void Build(SimulationMod mod)
    {
        _go = new GameObject("RO_LanCrowd");
        AudioSource Source(bool loop)
        {
            var s = _go!.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.loop = loop;
            s.spatialBlend = 0f;
            try { if (mod.soundManager?.effectsMixerGroup is { } g) s.outputAudioMixerGroup = g; } catch { }
            return s;
        }
        _bed = new[] { Source(false), Source(false) };
        _tension = Source(true);
        _shots = new[] { Source(false), Source(false), Source(false), Source(false) };
        _intensity = 0.3f;
        _aliveA = _aliveD = -1;
        StartBed(0, fade: 3f);
    }

    static void Stop()
    {
        _active = false;
        _mod = null;
        if (_go != null) { try { UnityEngine.Object.Destroy(_go); } catch { } }
        _go = null;
        _bed = Array.Empty<AudioSource>();
        _shots = Array.Empty<AudioSource>();
        _tension = null;
        foreach (var c in _clips.Values) { try { UnityEngine.Object.Destroy(c); } catch { } }
        _clips.Clear();
        _loadedBeds.Clear();
    }

    // --- reading the match ---

    [HarmonyPatch(typeof(SimManager), nameof(SimManager.Update)), HarmonyPostfix]
    static void Frame(SimManager __instance)
    {
        if (!_active || _mod == null) return;
        try
        {
            if (_mod.manager != __instance) return;
            var paused = _mod.soundManager?.IsPaused ?? false;
            Pause(paused);
            if (paused) return;
            var now = Time.unscaledTime;
            var skipping = __instance.IsSkippingToRoundEnd;

            var a = __instance.AliveAttackersCount();
            var d = __instance.AliveDefendersCount();
            if (a == 5 && d == 5 && (_aliveA < 5 || _aliveD < 5)) NewRound();
            if (_aliveA >= 0 && !skipping)
            {
                if (d < _aliveD) Kills(TeamSide.Attack, _aliveD - d, now);
                if (a < _aliveA) Kills(TeamSide.Defend, _aliveA - a, now);
            }
            _aliveA = a; _aliveD = d;

            if (!_clutch && a > 0 && d > 0 && (a == 1 && d >= 2 || d == 1 && a >= 2))
            {
                _clutch = true;
                _clutchSide = a == 1 ? TeamSide.Attack : TeamSide.Defend;
                if (!skipping) StartTension();
            }

            var bomb = __instance.IsBombPlanted();
            if (bomb && !_bomb && !skipping)
            {
                _intensity = Math.Min(1f, _intensity + 0.2f);
                Shot("ooh", 0.45f, delay: 0.3f);
            }
            _bomb = bomb;

            if (_roundEndAt > 0 && now >= _roundEndAt)
            {
                _roundEndAt = -1f;
                if (!skipping) RoundEndReaction();
                FadeTension();
            }

            Bed(now);
        }
        catch (Exception e)
        {
            Plugin.Log.LogError($"[LanCrowd] {e}");
            Stop();
        }
    }

    static void NewRound()
    {
        _bomb = _clutch = false;
        _killsA = _killsD = _burstA = _burstD = 0;
        _roundMaxKills = 0;
        FadeTension();
    }

    static void Kills(TeamSide by, int n, float now)
    {
        ref var kills = ref by == TeamSide.Attack ? ref _killsA : ref _killsD;
        ref var last = ref by == TeamSide.Attack ? ref _lastKillA : ref _lastKillD;
        ref var burst = ref by == TeamSide.Attack ? ref _burstA : ref _burstD;
        kills += n;
        burst = now - last < 4f ? burst + n : n;
        last = now;
        _intensity = Math.Min(1f, _intensity + 0.07f * n);
        if (_clutch && by == _clutchSide)
        {
            // the clutcher takes one more: every kill louder than the last
            var left = by == TeamSide.Attack ? _aliveD : _aliveA;
            Shot(left <= 2 ? "roar" : "cheer", 0.55f + 0.15f * (3 - Math.Min(3, left)), delay: 0.1f);
        }
        else if (burst >= 3) Shot("cheer", 0.6f, delay: 0.15f);
        else if (burst == 2 && Rng.NextDouble() < 0.5) Shot("ooh", 0.4f, delay: 0.1f);
    }

    [HarmonyPatch(typeof(SimulationMod), nameof(SimulationMod.RoundFinished)), HarmonyPostfix]
    static void RoundFinished(RoundData.RoundResult result)
    {
        if (!_active) return;
        try
        {
            _attackWon = SimulationMod.IsAttackWin(result);
            _roundEndAt = Time.unscaledTime + 0.15f; // the recorder's round data lands in the same frame
        }
        catch (Exception e) { Plugin.Log.LogWarning($"[LanCrowd] round end: {e.Message}"); }
    }

    [HarmonyPatch(typeof(MatchStatsRecorder), nameof(MatchStatsRecorder.FinishRecordingRoundInternal)), HarmonyPrefix]
    static void RoundRecorded(MatchStatsRecorder __instance)
    {
        if (!_active) return;
        try
        {
            var records = __instance._tempRoundRecods;
            if (records == null) return;
            foreach (var id in records.Keys)
                if (records[id] is { } r) _roundMaxKills = Math.Max(_roundMaxKills, r.Kills);
        }
        catch { }
    }

    static void RoundEndReaction()
    {
        var mod = _mod!;
        var winSide = _attackWon ? TeamSide.Attack : TeamSide.Defend;
        var winnerIsTeam1 = WinnerIsTeam1(mod, winSide);
        var home = winnerIsTeam1 ? _homeIsTeam1 : _homeIsTeam2;
        var visitorsWon = (_homeIsTeam1 || _homeIsTeam2) && !home;
        var (moment, label) = Moment(mod);

        if (_clutch && winSide == _clutchSide)
        {
            Shot("roar", 1f, delay: 0.05f);
            Shot("applause", 0.6f, delay: 1.6f);
            _intensity = 1f;
            Plugin.Log.LogInfo($"[LanCrowd] clutch won ({label})");
            return;
        }
        if (_roundMaxKills >= 4)
        {
            Shot("roar", _roundMaxKills >= 5 ? 1f : 0.85f, delay: 0.05f);
            if (_roundMaxKills >= 5) Shot("applause", 0.55f, delay: 1.4f);
            _intensity = 1f;
            return;
        }
        var loud = (0.5f + 0.4f * moment) * (home ? 1.2f : visitorsWon ? 0.7f : 1f);
        if (visitorsWon && moment < 0.6f) Shot("applause", 0.45f, delay: 0.1f);
        else
        {
            Shot(moment >= 0.8f ? "roar" : "cheer", loud, delay: 0.1f);
            if (Rng.NextDouble() < 0.3 + 0.4 * moment) Shot("applause", 0.35f * loud, delay: 0.9f + (float)Rng.NextDouble());
        }
        _intensity = Math.Max(_intensity, 0.35f + 0.6f * moment);
    }

    static bool WinnerIsTeam1(SimulationMod mod, TeamSide side)
    {
        try
        {
            var teams = mod.manager?.GetTeams();
            if (teams != null)
                for (var i = 0; i < teams.Length; i++)
                    if (teams[i] is { } t && t.side == side) return t.teamData.id == _team1Id;
        }
        catch { }
        return false;
    }

    /// 0..1: how big the moment is (score, match point, overtime), with a label for the log.
    static (float, string) Moment(SimulationMod mod)
    {
        try
        {
            var map = mod.CurrentMap;
            var score = map?.CalculateScore(_team1Id);
            if (score == null || score.Length < 2) return (0.3f, "?");
            int s1 = score[0], s2 = score[1];
            var half = Math.Max(1, mod.roundsInHalftime);
            var played = s1 + s2;
            var m = 0.2f;
            if (Math.Abs(s1 - s2) <= 2) m += 0.2f;
            if (played >= 2 * half) m += 0.35f;                     // overtime
            if (Math.Max(s1, s2) >= half && played < 2 * half) m += 0.3f; // match point (or past it in OT)
            if (Math.Max(s1, s2) == half + 1 && played < 2 * half + 1) m += 0.2f; // map won
            return (Math.Min(1f, m), $"{s1}-{s2}");
        }
        catch { return (0.3f, "?"); }
    }

    // --- playing ---

    static void Pause(bool paused)
    {
        foreach (var s in _bed.Concat(_shots).Append(_tension!))
        {
            if (s == null) continue;
            if (paused) s.Pause(); else s.UnPause();
        }
    }

    static void StartBed(int which, float fade)
    {
        var clip = Clip(Pick("ambience"));
        var s = _bed[which];
        if (clip == null) return;
        s.clip = clip;
        s.pitch = 1f + (float)(Rng.NextDouble() * 0.06 - 0.03);
        s.time = (float)(Rng.NextDouble() * Math.Max(0, clip.length - 30f));
        s.volume = 0f;
        s.Play();
        _bedNow = which;
        _bedFadeIn = fade;
    }

    static float _bedFadeIn;

    static void Bed(float now)
    {
        _intensity = Math.Max(0.15f, _intensity - Time.unscaledDeltaTime * 0.04f);
        var target = _base * (0.25f + 0.35f * _intensity);
        var cur = _bed[_bedNow];
        var other = _bed[1 - _bedNow];
        var step = Time.unscaledDeltaTime / Math.Max(0.5f, _bedFadeIn);
        cur.volume = Mathf.MoveTowards(cur.volume, target, step * Math.Max(target, 0.05f) * 2f);
        if (other.isPlaying)
        {
            other.volume = Mathf.MoveTowards(other.volume, 0f, step * 0.5f);
            if (other.volume <= 0.001f) other.Stop();
        }
        if (cur.clip != null && (!cur.isPlaying || cur.clip.length - cur.time < 5f)) StartBed(1 - _bedNow, fade: 4f);
        if (_tension != null && _tension.isPlaying)
        {
            var t = _clutch ? _base * 0.45f : 0f;
            _tension.volume = Mathf.MoveTowards(_tension.volume, t, Time.unscaledDeltaTime * 0.6f);
            if (!_clutch && _tension.volume <= 0.001f) _tension.Stop();
        }
    }

    static void StartTension()
    {
        if (_tension == null) return;
        var clip = Clip(Pick("tension"));
        if (clip == null) return;
        _tension.clip = clip;
        _tension.pitch = 1f + (float)(Rng.NextDouble() * 0.08 - 0.04);
        _tension.time = (float)(Rng.NextDouble() * Math.Max(0, clip.length - 4f));
        _tension.volume = 0f;
        _tension.Play();
        _intensity = Math.Max(_intensity, 0.7f);
    }

    static void FadeTension() => _clutch = false;

    static void Shot(string kind, float volume, float delay)
    {
        var now = Time.unscaledTime;
        if (_lastPlayed.TryGetValue(kind, out var t) && now - t < 1.2f) return;
        var clip = Clip(Pick(kind));
        if (clip == null) return;
        var source = _shots.FirstOrDefault(s => !s.isPlaying) ?? _shots.OrderBy(s => s.volume).First();
        source.Stop();
        source.clip = clip;
        source.pitch = 1f + (float)(Rng.NextDouble() * 0.12 - 0.06);
        source.volume = Math.Clamp(_base * volume * (0.85f + (float)Rng.NextDouble() * 0.3f), 0f, 1f);
        source.PlayDelayed(delay + (float)Rng.NextDouble() * 0.2f);
        _lastPlayed[kind] = now;
    }

    /// A file of this kind, not one of the last few played.
    static string? Pick(string kind)
    {
        var files = _files.TryGetValue(kind, out var f) ? f : null;
        if (files == null || files.Count == 0) return null;
        if (!_recent.TryGetValue(kind, out var recent)) _recent[kind] = recent = new Queue<string>();
        var avoid = Math.Min(3, files.Count - 1);
        var choices = files.Where(x => !recent.Contains(x)).ToList();
        var pick = choices[Rng.Next(choices.Count)];
        recent.Enqueue(pick);
        while (recent.Count > avoid) recent.Dequeue();
        return pick;
    }

    static AudioClip? Clip(string? path)
    {
        if (path == null) return null;
        if (_clips.TryGetValue(path, out var c) && c != null) return c;
        try
        {
            var (samples, channels, rate) = ReadWav(File.ReadAllBytes(path));
            var clip = AudioClip.Create(Path.GetFileNameWithoutExtension(path), samples.Length / channels, channels, rate, false);
            clip.SetData(samples, 0);
            clip.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _clips[path] = clip;
            Evict(path);
            return clip;
        }
        catch (Exception e)
        {
            Plugin.Log.LogWarning($"[LanCrowd] {Path.GetFileName(path)}: {e.Message}");
            foreach (var list in _files.Values) list.Remove(path);
            return null;
        }
    }

    static readonly Queue<string> _loadedBeds = new();

    /// Ambience beds are 90 s each (16 MB as floats): keep only the ones playing. Reactions are
    /// short; past 40 of them the oldest that is not playing goes.
    static void Evict(string loaded)
    {
        bool Playing(AudioClip c) => _bed.Concat(_shots).Append(_tension!).Any(s => s != null && s.clip == c && s.isPlaying);
        if (_files["ambience"].Contains(loaded))
        {
            _loadedBeds.Enqueue(loaded);
            while (_loadedBeds.Count > 2)
            {
                var old = _loadedBeds.Dequeue();
                if (_clips.TryGetValue(old, out var c) && !Playing(c)) { UnityEngine.Object.Destroy(c); _clips.Remove(old); }
            }
            return;
        }
        if (_clips.Count <= 42) return;
        foreach (var (path, c) in _clips.ToList())
        {
            if (path == loaded || _loadedBeds.Contains(path) || Playing(c)) continue;
            UnityEngine.Object.Destroy(c);
            _clips.Remove(path);
            if (_clips.Count <= 36) break;
        }
    }

    /// 16-bit PCM WAV to floats.
    static (float[] Samples, int Channels, int Rate) ReadWav(byte[] b)
    {
        if (b.Length < 44 || b[0] != 'R' || b[8] != 'W') throw new InvalidDataException("not a WAV file");
        int channels = 1, rate = 44100, bits = 16, pos = 12;
        while (pos + 8 <= b.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, pos, 4);
            var size = BitConverter.ToInt32(b, pos + 4);
            var body = pos + 8;
            if (id == "fmt ")
            {
                channels = BitConverter.ToInt16(b, body + 2);
                rate = BitConverter.ToInt32(b, body + 4);
                bits = BitConverter.ToInt16(b, body + 14);
            }
            else if (id == "data")
            {
                if (bits != 16) throw new InvalidDataException($"{bits}-bit WAV (16-bit expected)");
                var n = Math.Min(size, b.Length - body) / 2;
                var f = new float[n];
                for (var i = 0; i < n; i++) f[i] = BitConverter.ToInt16(b, body + 2 * i) / 32768f;
                return (f, channels, rate);
            }
            pos = body + size + (size & 1);
        }
        throw new InvalidDataException("no data chunk");
    }
}
