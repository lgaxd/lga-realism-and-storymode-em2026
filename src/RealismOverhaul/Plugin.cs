using BepInEx;
using BepInEx.Logging;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;

namespace RealismOverhaul;

[BepInPlugin(Guid, Name, Version)]
public class Plugin : BasePlugin
{
    public const string Guid = "lga.esportsmanager2026.realismoverhaul";
    public const string Name = "Realism Overhaul";
    public const string Version = "0.1.0";

    internal static ManualLogSource Log = null!;
    internal static Features.FeatureFlags Flags = null!;

    public override void Load()
    {
        Log = base.Log;
        Flags = new Features.FeatureFlags(Config);
        Log.LogInfo($"{Name} {Version} loading");

        if (Flags.ClassInjectionSelfTest.Value)
            Infrastructure.ClassInjectionSelfTest.Run();

        if (Flags.BackgroundThrottle.Value)
            Infrastructure.BackgroundThrottle.Start();

        var harmony = new Harmony(Guid);
        Infrastructure.Headlines.Apply(harmony);
        if (Flags.OveragePlayer.Value)
            Features.OveragePlayer.Apply(harmony);
        if (Flags.TournamentRegistration.Value)
            Features.TournamentRegistration.Apply(harmony);
        if (Flags.AcademyMatchdays.Value)
            Features.AcademyMatchdays.Apply(harmony);
        if (Flags.Comeback.Value)
            Features.Comeback.Apply(harmony);
        if (Flags.RetiredCoach.Value)
            Features.RetiredCoach.Apply(harmony);
        if (Flags.EmergencySub.Value)
            Features.EmergencySub.Apply(harmony);
        if (Flags.OverlappingTournaments.Value)
            Features.DoubleMatchday.Apply(harmony);
        if (Flags.Roles.Value)
            Features.Roles.Apply(harmony);
        if (Flags.MapFamiliarity.Value)
            Features.MapFamiliarity.Apply(harmony);
        if (Flags.RosterSuggestions.Value)
            Features.RosterSuggestions.Apply(harmony);
        if (Flags.RegionalTournaments.Value)
            Features.Regions.Apply(harmony);
        if (Flags.Vrs.Value)
        {
            Features.Vrs.Apply(harmony);
            Features.VrsUi.Apply(harmony);
        }

        if (Flags.ProfileUi.Value)
            Features.ProfileUi.Apply(harmony);
        if (Flags.CtPositionsUi.Value)
            Features.CtPositionsUi.Apply(harmony);

        if (Flags.QuickScrim.Value)
            Features.QuickScrim.Apply(harmony);
        if (Flags.IglPlaybook.Value)
            Features.IglPlaybook.Apply(harmony);
        Features.SmallPoolVeto.Apply(harmony); // a fix, not an option: without it a small pool's veto never ends
        Features.TitleFreeze.Apply(harmony); // a fix too: a runner-up refused to sell "after a title"
        if (Flags.WatchRewards.Value)
            Features.WatchRewards.Apply(harmony);
        if (Flags.LanCrowd.Value)
            Features.LanCrowd.Apply(harmony);
        if (Flags.RoundSwing.Value)
            Features.RoundSwing.Apply(harmony);
        if (Flags.SponsorTiers.Value)
            Features.SponsorTiers.Apply(harmony);
        if (Flags.Relationships.Value)
            Features.Relationships.Apply(harmony);
        if (Flags.Languages.Value)
            Features.Languages.Apply(harmony);
        if (Flags.BankLoans.Value)
            Features.BankLoans.Apply(harmony);
        if (Flags.CeoCareer.Value)
            Features.CeoCareer.Apply(harmony);
        if (Flags.Discipline.Value)
            Features.Discipline.Apply(harmony);
        if (Flags.Brand.Value)
            Features.Brand.Apply(harmony);
        if (Flags.CsSource.Value)
            Features.CsSource.Apply(harmony);
        if (Flags.Lifestyle.Value && Flags.CeoCareer.Value)
            Features.Lifestyle.Apply(harmony);

        if (Flags.ExportDefaultDatabase.Value)
            Infrastructure.EmdbExport.Run();

        if (Flags.StoryMode.Value)
            StoryMode.StoryStart.Apply(harmony);

        if (Flags.UiCensus.Value)
            Infrastructure.UiCensus.Start();

        if (Flags.DumpUi.Value)
            Infrastructure.UiDump.Apply(harmony);

        Log.LogInfo($"{Name} loaded");
    }
}
