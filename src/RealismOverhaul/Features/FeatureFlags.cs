using BepInEx.Configuration;

namespace RealismOverhaul.Features;

/// One on/off switch per feature (ADR 0003).
public class FeatureFlags(ConfigFile config)
{
    public ConfigEntry<bool> OveragePlayer { get; } = config.Bind("Features", "OveragePlayer", true,
        "Allow one Academy player older than the Academy age limit (the Overage Player).");

    public ConfigEntry<bool> TournamentRegistration { get; } = config.Bind("Features", "TournamentRegistration", true,
        "Allow registering for a tournament while committed to another one when their dates do not overlap.");

    public ConfigEntry<bool> OverlappingTournaments { get; } = config.Bind("Features", "OverlappingTournaments", true,
        "Also allow overlapping tournaments: at most 2 at once and never 2 LANs. Same-day matches are played in sequence.");

    public ConfigEntry<float> DoubleMatchdayFatigue { get; } = config.Bind("Tuning", "DoubleMatchdayFatigue", 0.05f,
        new ConfigDescription("Power penalty for a team's second match on the same day (0.05 = 5%).",
            new AcceptableValueRange<float>(0f, 0.5f)));

    public ConfigEntry<bool> AcademyMatchdays { get; } = config.Bind("Features", "AcademyMatchdays", true,
        "Academy matches stop the calendar like Main Roster matches (watch or simulate).");

    public ConfigEntry<bool> AiOverageRetention { get; } = config.Bind("Features", "AiOverageRetention", true,
        "AI Academies sometimes keep one player who aged out (preferably their IGL) instead of selling them.");

    public ConfigEntry<int> AiOverageRetentionChance { get; } = config.Bind("Tuning", "AiOverageRetentionChance", 15,
        new ConfigDescription("Percent chance per season that an AI Academy keeps one player who aged out.",
            new AcceptableValueRange<int>(0, 100)));

    public ConfigEntry<bool> Comeback { get; } = config.Bind("Features", "Comeback", true,
        "Retired players can be signed again within ComebackMaxYears of retiring.");

    public ConfigEntry<bool> RetiredCoach { get; } = config.Bind("Features", "RetiredCoach", true,
        "Retired players' transfer tab gets a 'Hire as coach' button.");

    public ConfigEntry<int> ComebackMaxYears { get; } = config.Bind("Tuning", "ComebackMaxYears", 5,
        new ConfigDescription("Years after retiring during which a player can come back.", new AcceptableValueRange<int>(0, 20)));

    public ConfigEntry<float> ComebackDecayPerYear { get; } = config.Bind("Tuning", "ComebackDecayPerYear", 0.05f,
        new ConfigDescription("Mechanical skill loss per year retired (0.05 = 5%).", new AcceptableValueRange<float>(0f, 0.5f)));

    public ConfigEntry<float> ComebackMaxDecay { get; } = config.Bind("Tuning", "ComebackMaxDecay", 0.20f,
        new ConfigDescription("Maximum total mechanical skill loss on a Comeback.", new AcceptableValueRange<float>(0f, 0.9f)));

    public ConfigEntry<bool> EmergencySub { get; } = config.Bind("Features", "EmergencySub", true,
        "A coach who used to be a player steps in when your team cannot field five (instead of a forfeit).");

    public ConfigEntry<bool> Roles { get; } = config.Bind("Features", "Roles", true,
        "Realistic Roles (Entry, Trader, Support, Lurker, AWPer, Anchor) shown on profiles, with a Role Balance effect on matches.");

    public ConfigEntry<float> RoleBalanceStrength { get; } = config.Bind("Tuning", "RoleBalanceStrength", 1f,
        new ConfigDescription("Scales the Role Balance bonus/penalty (0 = off, 1 = default, max -8%/+2% at 1).",
            new AcceptableValueRange<float>(0f, 2f)));

    public ConfigEntry<bool> MapFamiliarity { get; } = config.Bind("Features", "MapFamiliarity", true,
        "Per-player Map Familiarity and Side Bias affect map results; CT Positions are assigned by Role. Data is saved next to the game's save.");

    public ConfigEntry<float> FamiliarityStrength { get; } = config.Bind("Tuning", "FamiliarityStrength", 0.5f,
        new ConfigDescription("Weight of the lineups' Map Familiarity relative to the game's own team map mastery.",
            new AcceptableValueRange<float>(0f, 2f)));

    public ConfigEntry<float> SideBiasStrength { get; } = config.Bind("Tuning", "SideBiasStrength", 0.3f,
        new ConfigDescription("Weight of Side Bias on CT- or T-sided maps (fraction of the game's maximum map mastery points).",
            new AcceptableValueRange<float>(0f, 1f)));

    public ConfigEntry<bool> RosterSuggestions { get; } = config.Bind("Features", "RosterSuggestions", true,
        "The coach emails up to 3 replacement suggestions (same Role, within budget) when a Main Roster player is in a Performance Slump.");

    public ConfigEntry<float> SlumpThreshold { get; } = config.Bind("Tuning", "SlumpThreshold", 0.10f,
        new ConfigDescription("How far below his own baseline a player's recent rating must be (0.10 = 10%).", new AcceptableValueRange<float>(0.02f, 0.5f)));

    public ConfigEntry<int> SlumpWindowDays { get; } = config.Bind("Tuning", "SlumpWindowDays", 42,
        new ConfigDescription("Length of the recent window compared against the baseline.", new AcceptableValueRange<int>(14, 120)));

    public ConfigEntry<int> SlumpMinMaps { get; } = config.Bind("Tuning", "SlumpMinMaps", 12,
        new ConfigDescription("Minimum maps in both the recent window and the baseline.", new AcceptableValueRange<int>(3, 60)));

    public ConfigEntry<int> SlumpCooldownDays { get; } = config.Bind("Tuning", "SlumpCooldownDays", 60,
        new ConfigDescription("Days before the same player can trigger another suggestion.", new AcceptableValueRange<int>(7, 365)));

    public ConfigEntry<bool> RegionalTournaments { get; } = config.Bind("Features", "RegionalTournaments", true,
        "Tournaments naming a Subregion, and Online T3/T4 tournaments, are restricted to teams from that Subregion.");

    public ConfigEntry<bool> Vrs { get; } = config.Bind("Features", "VRS", true,
        "Valve Regional Standings decide who is invited to tournaments, by Region quota (blended with the game's ERS until 6 months of history exist).");

    public ConfigEntry<bool> ProfileUi { get; } = config.Bind("Features", "ProfileUi", true,
        "Player profile: Role selector under 'Player roles', and a Maps/Radar toggle with Map Familiarity bars.");

    public ConfigEntry<bool> CtPositionsUi { get; } = config.Bind("Features", "CtPositionsUi", true,
        "Map training screen: set your Main Roster's CT Positions per map.");

    public ConfigEntry<bool> QuickScrim { get; } = config.Bind("Features", "QuickScrim", true,
        "Scrim invites get a Simulate button: the scrim is resolved without the 3D match, with the same map training.");

    public ConfigEntry<bool> IglPlaybook { get; } = config.Bind("Features", "IglPlaybook", true,
        "The IGL fills the empty slots of every strategy and builds a playbook per map in his style; simulated matches play it.");

    public ConfigEntry<bool> WatchRewards { get; } = config.Bind("Features", "WatchRewards", true,
        "Watching your own official match to the end gives Team Bond, Coach Reading experience and a Video Review (faster training for a week).");

    public ConfigEntry<bool> RoundSwing { get; } = config.Bind("Features", "RoundSwing", true,
        "Round Swing (round win chance a player adds per round, estimated from kills, opening duels, trades, clutches, the bomb and damage) on each map's scoreboard and the player's statistics page.");

    public ConfigEntry<bool> SponsorTiers { get; } = config.Bind("Features", "SponsorTiers", true,
        "Each sponsor tier has requirements (world ranking, a recent result, a sponsor of the tier below), listed on the sponsor's page; offers wait until they are met.");

    public ConfigEntry<bool> Relationships { get; } = config.Bind("Features", "Relationships", true,
        "Now and then two teammates become a Duo (both play better together) or Rivals (both play worse), likelier a Duo between players of one country; it grows over months together and shows in their profiles.");

    public ConfigEntry<bool> Languages { get; } = config.Bind("Features", "Languages", true,
        "Players speak languages (native, English and more, by %). Language Cohesion comes from them, players learn the language of a three-player core, and AI clubs prefer players who speak their language.");

    public ConfigEntry<float> LanguageCohesionWeight { get; } = config.Bind("Tuning", "LanguageCohesionWeight", 4f,
        new ConfigDescription("How much more Language Cohesion counts in match odds than in the base game (1 = the game's weight).", new AcceptableValueRange<float>(0f, 6f)));

    public ConfigEntry<bool> BankLoans { get; } = config.Bind("Features", "BankLoans", true,
        "A BANK button on the Finances screen: borrow up to four months of income at a rate set by the world ranking, repaid on the 1st of each month; missed installments block paid transfers and B+ sponsors, three in a row are a default.");

    public ConfigEntry<bool> CeoCareer { get; } = config.Bind("Features", "CeoCareer", true,
        "The board reviews the CEO every month (confidence on a BOARD button in Finances); a CEO it loses faith in is fired and picks a new club from offers, and a successful one may be approached by bigger clubs.");

    public ConfigEntry<bool> Lifestyle { get; } = config.Bind("Features", "Lifestyle", true,
        "The CEO's personal life (a tab in the CEO panel): a personal wallet with salary and lifestyle bills, an own-salary setting, a cut of prize money, and health that follows working hours and vacations and weighs on the CEO's attributes.");

    public ConfigEntry<bool> Discipline { get; } = config.Bind("Features", "Discipline", true,
        "Rare bans (cheating, match-fixing, misconduct, doping), Permanent Leaves (injury, burnout, studies, family) and military service take players out of professional play. Never deaths.");

    public ConfigEntry<float> DisciplineRate { get; } = config.Bind("Tuning", "DisciplineRate", 1f,
        new ConfigDescription("How often bans, leaves and military service happen (1 = a few of each a year worldwide, 0 = never).", new AcceptableValueRange<float>(0f, 5f)));

    public ConfigEntry<bool> Brand { get; } = config.Bind("Features", "Brand", true,
        "The starters' PR sets a Pay Band that multiplies sponsor income; the club has fans (from PR, ranking, results and the era) who bring store and stream income, make players keener to sign and move the board; titles raise players' PR.");

    public ConfigEntry<bool> CsSource { get; } = config.Bind("Features", "CsSource", true,
        "A 'Play in CS:Source' button on the pre-match screen: play the match in Counter-Strike: Source as one of your players, against bots named after the real ones; the result counts (set up once with tools/css/install.py).");

    public ConfigEntry<string> CsSourcePath { get; } = config.Bind("Features", "CsSourcePath", "",
        "Folder of Counter-Strike: Source (empty: next to Esports Manager 2026 in the Steam library).");

    public ConfigEntry<bool> CsSourceEraRules { get; } = config.Bind("Tuning", "CsSourceEraRules", false,
        "Counter-Strike: Source matches with the era's rules (MR15 before CS2) instead of Esports Manager 2026's (MR12).");

    public ConfigEntry<float> CsSourceBotSkill { get; } = config.Bind("Tuning", "CsSourceBotSkill", 1f,
        new ConfigDescription("How good the Counter-Strike: Source bots are (1 = very hard, from each player's attributes; lower is easier).", new AcceptableValueRange<float>(0.5f, 1.5f)));

    public ConfigEntry<bool> DisciplineTest { get; } = config.Bind("Debug", "DisciplineTest", false,
        "Set to true to have one player of your main roster banned on the next day (to try Discipline); it switches itself back off.");

    public ConfigEntry<bool> CeoTestFiring { get; } = config.Bind("Debug", "CeoTestFiring", false,
        "Set to true to be fired on the next day (to try the job offers); it switches itself back off.");

    public ConfigEntry<bool> LanCrowd { get; } = config.Bind("Features", "LanCrowd", true,
        "A live crowd while watching LAN matches (CC0 sounds from tools/crowd/fetch_crowd.py in plugins/RealismOverhaul/crowd).");

    public ConfigEntry<float> CrowdVolume { get; } = config.Bind("Tuning", "CrowdVolume", 0.8f,
        new ConfigDescription("Volume of the LAN crowd (on top of the game's effects volume).", new AcceptableValueRange<float>(0f, 1.5f)));

    public ConfigEntry<bool> BackgroundThrottle { get; } = config.Bind("Performance", "BackgroundThrottle", true,
        "Lower the frame rate while the game is unfocused or minimized, to cut CPU/GPU load and heat.");

    public ConfigEntry<int> BackgroundFps { get; } = config.Bind("Performance", "BackgroundFps", 10,
        new ConfigDescription("Frame rate while the game is unfocused or minimized.", new AcceptableValueRange<int>(1, 60)));

    public ConfigEntry<int> ForegroundFpsCap { get; } = config.Bind("Performance", "ForegroundFpsCap", 60,
        new ConfigDescription("Frame rate cap while the game is focused (0 = keep the game's own setting). 60 is plenty for a manager game.",
            new AcceptableValueRange<int>(0, 360)));

    public ConfigEntry<bool> ForceRosterSuggestionTest { get; } = config.Bind("Diagnostics", "ForceRosterSuggestionTest", false,
        "Set to true to receive one Roster Suggestion email on the next day change, for your weakest Main Roster player, without waiting for a real Performance Slump. Turns itself off.");

    public ConfigEntry<bool> DumpUi { get; } = config.Bind("Diagnostics", "DumpUi", true,
        "Write the layout of the profile, squad and map training screens to BepInEx/RealismOverhaul-ui-dump.txt (once per screen per session).");

    public ConfigEntry<bool> StoryMode { get; } = config.Bind("Story Mode", "StoryMode", true,
        "Story Mode: start a career on a historical date from the Database screen (start packs from tools/storydata).");

    public ConfigEntry<bool> OrgMarket { get; } = config.Bind("Story Mode", "OrgMarket", true,
        "Story Mode: the organizations that were big in real life buy the best players of the clans, some of them badly; clans cannot sign stars.");

    public ConfigEntry<bool> UiCensus { get; } = config.Bind("Diagnostics", "UiCensus", false,
        "Record the colours, sprites and fonts the game's UI uses to BepInEx/RealismOverhaul-ui-census.txt while you browse (for Story Mode's Era Themes).");

    public ConfigEntry<bool> ExportDefaultDatabase { get; } = config.Bind("Diagnostics", "ExportDefaultDatabase", true,
        "Export the game's default database tables (CSV) to BepInEx/RealismOverhaul-emdb once, for Story Mode. Turns itself off.");

    public ConfigEntry<string> ExportExtraDatabases { get; } = config.Bind("Diagnostics", "ExportExtraDatabases", "",
        "Extra .emdb files to export alongside the default database (full paths, separated by ';').");

    public ConfigEntry<bool> ClassInjectionSelfTest { get; } = config.Bind("Diagnostics", "ClassInjectionSelfTest", true,
        "At startup, check that class injection and delegate conversion work (needed for custom UI).");
}
