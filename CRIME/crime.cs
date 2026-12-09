// ============================================================================
//  CRIME — Streamer.bot chat game  ·  single action, instant resolution
//  ----------------------------------------------------------------------------
//  Built on the architecture of Hold The Line, which is built on the
//  architecture of aaskjer's Streamer.bot Battleship
//  (https://github.com/aaskjer/Battleship-Game).
//
//  One command (!crime) -> one action -> one Execute C# Code sub-action.
//  No ticker, no build phase, no game loop. The whole state machine is one
//  atomic command execution:
//
//      cooldown check -> pick tier -> pick crime -> roll -> settle
//      -> strikes/streak -> cooldown stamp -> overlay event
//
//  COMMAND ID: paste the real !crime command ID over the placeholder below.
//  Recreating the command in Streamer.bot changes its ID and silently stops
//  routing — re-paste it here if that happens.
//
//  External dependencies: NONE. No TawmaeUI, no extension lookups. Points are
//  read/written through the CPH user-var API on the platform-correct store.
// ============================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

// ---------------------------------------------------------------------------
//  Settings model
// ---------------------------------------------------------------------------

public class CrimeTier
{
    public string Name { get; set; } = "Petty";
    public int Weight { get; set; } = 60;
    public long RewardMin { get; set; } = 10;
    public long RewardMax { get; set; } = 25;
    public long FineMin { get; set; } = 5;
    public long FineMax { get; set; } = 15;
    public double SuccessRate { get; set; } = 60;   // percent, 0-100
}

public class CrimeDef
{
    public string Name { get; set; } = "";
    public string ActionText { get; set; } = "";    // present tense: "robbing a convenience store"
    public string SuccessText { get; set; } = "";   // past tense:    "robbed a convenience store"
    public string Tier { get; set; } = "Petty";
}

public class CrimeEvent
{
    public string Name { get; set; } = "";
    public string Outcome { get; set; } = "success";   // "success" | "fail"
    public int Weight { get; set; } = 1;
    public double Multiplier { get; set; } = 1.0;
    public string Text { get; set; } = "";
}

public class Settings
{
    // --- master switches ---
    public bool Enabled { get; set; } = true;
    public bool FreeGame { get; set; } = false;                 // no points move; everything else runs
    public bool UseBot { get; set; } = true;
    public bool SendAction { get; set; } = false;
    public string NumberSeparator { get; set; } = ",";

    // --- platforms ---
    public bool TwitchEnabled { get; set; } = true;
    public bool YouTubeEnabled { get; set; } = true;
    public bool KickEnabled { get; set; } = false;

    // --- moderation ---
    public string BlockedUsers { get; set; } = "";
    public string BlockedGroups { get; set; } = "";
    public string AddictedUsers { get; set; } = "";
    public string AddictedGroups { get; set; } = "";

    // --- currency ---
    public string PointsVariable { get; set; } = "points";
    public string PointsVarName { get; set; } = "Points";

    // --- crime tuning ---
    public int CooldownMinutes { get; set; } = 15;                 // base wait after any crime
    // Dynamic cooldown: a recent rap sheet makes you wait longer, a hot streak
    // lets you go sooner. Both are applied to CooldownMinutes, never below MinCooldownMinutes.
    public int CaughtCooldownPenaltyMinutes { get; set; } = 5;     // extra minutes per active strike
    public int HotStreakCooldownCutMinutes { get; set; } = 2;      // minutes cut per success past the streak threshold
    public int MinCooldownMinutes { get; set; } = 5;               // floor for the dynamic cooldown
    public double AddictedMultiplier { get; set; } = 0.5;       // success rate x this for addicted users
    public int MaxStrikes { get; set; } = 3;
    public double StrikeFineMultiplier { get; set; } = 0.25;    // fine x (1 + this x strikes)
    public int StrikeDecayDays { get; set; } = 7;
    public bool ClampBalanceAtZero { get; set; } = true;
    public double CritSuccessChance { get; set; } = 0.05;
    public double CritFailChance { get; set; } = 0.05;
    public double CritMultiplier { get; set; } = 1.5;
    public int StreakAnnounceThreshold { get; set; } = 3;
    public double EventChance { get; set; } = 0.20;                // chance a random event fires on a crime
    public List<CrimeEvent> Events { get; set; } = new List<CrimeEvent>
    {
        new CrimeEvent { Name = "Tip-off", Outcome = "success", Weight = 3, Multiplier = 1.25, Text = "📞 An anonymous tip-off. The take is bigger." },
        new CrimeEvent { Name = "Lucky break", Outcome = "success", Weight = 2, Multiplier = 1.5, Text = "🍀 A lucky break. Jackpot." },
        new CrimeEvent { Name = "Witness", Outcome = "success", Weight = 2, Multiplier = 0.6, Text = "👀 A witness saw it. The take is smaller." },
        new CrimeEvent { Name = "Cop bribed", Outcome = "fail", Weight = 2, Multiplier = 0.5, Text = "💵 You bribed the desk sergeant. The fine is cut." },
        new CrimeEvent { Name = "Bodycam", Outcome = "fail", Weight = 2, Multiplier = 1.5, Text = "🎥 Bodycam footage. The fine is up." }
    };

    // --- crime table ---
    public List<CrimeTier> Tiers { get; set; } = new List<CrimeTier>
    {
        new CrimeTier { Name = "Petty", Weight = 60, RewardMin = 10,  RewardMax = 25,  FineMin = 5,   FineMax = 15,   SuccessRate = 60 },
        new CrimeTier { Name = "Pro",   Weight = 30, RewardMin = 25,  RewardMax = 60,  FineMin = 20,  FineMax = 40,   SuccessRate = 45 },
        new CrimeTier { Name = "Heist", Weight = 10, RewardMin = 80,  RewardMax = 200, FineMin = 50,  FineMax = 100,  SuccessRate = 25 }
    };

    public List<CrimeDef> Crimes { get; set; } = new List<CrimeDef>
    {
        new CrimeDef { Name = "Pickpocketing a tourist",      ActionText = "pickpocketing a tourist",      SuccessText = "pickpocketed a tourist",      Tier = "Petty" },
        new CrimeDef { Name = "Selling fake merch",           ActionText = "selling fake merch",           SuccessText = "sold fake merch",             Tier = "Petty" },
        new CrimeDef { Name = "Scamming a viewer",            ActionText = "scamming a viewer",            SuccessText = "scammed a viewer",            Tier = "Petty" },
        new CrimeDef { Name = "Hacking an ATM",               ActionText = "hacking an ATM",               SuccessText = "hacked an ATM",               Tier = "Pro"   },
        new CrimeDef { Name = "Robbing a convenience store",  ActionText = "robbing a convenience store",  SuccessText = "robbed a convenience store",  Tier = "Pro"   },
        new CrimeDef { Name = "Stealing a police car",        ActionText = "stealing a police car",        SuccessText = "stole a police car",          Tier = "Heist" },
        new CrimeDef { Name = "Counterfeiting channel points",ActionText = "counterfeiting channel points",SuccessText = "counterfeited channel points",Tier = "Heist" },
        new CrimeDef { Name = "Running a Ponzi scheme",       ActionText = "running a Ponzi scheme",       SuccessText = "ran a Ponzi scheme",          Tier = "Heist" }
    };

    // --- overlay ---
    public string OverlayFolder { get; set; } = "Overlay";
    public double OverlayScale { get; set; } = 1.0;
    public double OverlayFontScale { get; set; } = 1.0;
    public int OverlayHoldSec { get; set; } = 8;
    public bool OverlayAnimationsEnabled { get; set; } = true;
    // DREAMGLASS palette. PanelColour is drawn at 52-72% alpha over layered
    // gradients, so it wants to be a dark neutral rather than a pure black.
    public string OverlayTextColor { get; set; } = "#E9EEF3";
    public string OverlayPanelColor { get; set; } = "#0C1116";
    public string OverlayBorderColor { get; set; } = "#2BA61E";
    public string OverlaySuccessColor { get; set; } = "#CCCD25";
    public string OverlayDangerColor { get; set; } = "#E0503C";
    // The aqua accent. Empty = derived from OverlayBorderColor (lifted toward
    // white, then cooled toward the sky) so every dreamy tint still traces back
    // to a configured hex. Set it to pin the wash by hand.
    public string OverlayAccentColor { get; set; } = "";

    // --- Streamer.bot native cooldown (UX only; the user var is authoritative) ---
    public bool UseBotCD { get; set; } = true;
    public bool SendActionCD { get; set; } = false;
    public int GlobalCooldown { get; set; } = 0;
    public int UserCooldown { get; set; } = 0;

    // --- logging ---
    public bool LogToFile { get; set; } = true;

    // --- chat templates ({user} {crime} {amount} {balance} {strikes} {streak} {tier} {points}) ---
    public string MsgSuccess { get; set; } = "😈 {user} {crime} and earned {amount} {points}! Balance: {balance}{event}";
    public string MsgFail { get; set; } = "🚔 {user} got caught {crime}! Paid {amount} {points} in fines. Balance: {balance}{event}";
    public string MsgCritSuccess { get; set; } = "🔥 {user} {crime} — CRITICAL! {amount} {points}! Balance: {balance}";
    public string MsgCritFail { get; set; } = "🚨 {user} got caught {crime} — WORST CASE! {amount} {points} in fines. Balance: {balance}";
    public string MsgStreak { get; set; } = "🔥 {user} is on a hot streak — {streak} crimes in a row!";
    public string MsgMaxStrikes { get; set; } = "🚔 {user} is laying low after a rap sheet — cooldown doubled.";
    public string MsgCooldown { get; set; } = "@{user}, lay low! Try again in {time}.";
    public string MsgDisabled { get; set; } = "@{user}, the crime ring is closed right now.";
    public string MsgPlatformDisabled { get; set; } = "Crime is not enabled on this platform.";
    public string GlobalCooldownMsg { get; set; } = "Crime is on global cooldown. Try again in {0} seconds.";
    public string UserCooldownMsg { get; set; } = "@{0}, you're on cooldown. Try again in {1} seconds.";

    // --- paths ---
    private static string BaseFolder
    {
        get
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var folder = Path.Combine(baseDir, "Chat Games", "Crime");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    private static string FilePath => Path.Combine(BaseFolder, "CRM-Settings.json");

    public static string LogDirectory => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Chat Games", "Logs");

    public static string ActionLogPath => Path.Combine(LogDirectory, $"CRM-log-{DateTime.Now:yyyy-MM-dd}.txt");

    public string GetOverlayDirectory()
    {
        var dir = ResolveOverlayDirectory(OverlayFolder);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string ResolveOverlayDirectory(string configured)
    {
        var fallback = Path.Combine(BaseFolder, "Overlay");
        try
        {
            if (string.IsNullOrWhiteSpace(configured)) return fallback;
            var trimmed = configured.Trim();
            return Path.IsPathRooted(trimmed) ? trimmed : Path.Combine(BaseFolder, trimmed);
        }
        catch (Exception) { return fallback; }
    }

    public string GetOverlayHtmlPath() => Path.Combine(GetOverlayDirectory(), "crime_overlay.html");
    public string GetOverlayStatePath() => Path.Combine(GetOverlayDirectory(), "crime_state.json");
    public string GetFlavorPath() => Path.Combine(GetOverlayDirectory(), "flavor.json");
    public string GetLeaderboardPath() => Path.Combine(GetOverlayDirectory(), "leaderboard.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                // Replace, not Append: without this Newtonsoft adds the file's
                // tiers/crimes to the inline defaults instead of replacing them.
                var serializerSettings = new JsonSerializerSettings
                {
                    ObjectCreationHandling = ObjectCreationHandling.Replace
                };
                var loaded = JsonConvert.DeserializeObject<Settings>(json, serializerSettings) ?? new Settings();
                if (loaded.Tiers == null || loaded.Tiers.Count == 0) loaded.Tiers = new Settings().Tiers;
                if (loaded.Crimes == null || loaded.Crimes.Count == 0) loaded.Crimes = new Settings().Crimes;
                if (loaded.CooldownMinutes < 0) loaded.CooldownMinutes = 0;
                if (loaded.MaxStrikes < 0) loaded.MaxStrikes = 0;
                if (loaded.StrikeDecayDays < 1) loaded.StrikeDecayDays = 7;
                if (loaded.OverlayHoldSec < 1) loaded.OverlayHoldSec = 8;
                return loaded;
            }

            // First run: write the defaults so the file exists and is hand-editable.
            var defaults = new Settings();
            File.WriteAllText(FilePath, JsonConvert.SerializeObject(defaults, Formatting.Indented), Encoding.UTF8);
            return defaults;
        }
        catch (Exception)
        {
        }
        return new Settings();
    }
}

// ---------------------------------------------------------------------------
//  Flavor / leaderboard asset models
// ---------------------------------------------------------------------------

public class FlavorData
{
    public string Title { get; set; } = "";
    public string Wanted { get; set; } = "";
    public string Success { get; set; } = "";
    public string Fail { get; set; } = "";
    public string CritSuccess { get; set; } = "";
    public string CritFail { get; set; } = "";
}

public class LeaderboardEntry
{
    public string User { get; set; } = "";
    public string Platform { get; set; } = "";
    public string UserId { get; set; } = "";
    public long Earned { get; set; }
    public long Fined { get; set; }
    public long Arrests { get; set; }
    public long BestStreak { get; set; }
    public long Games { get; set; }
}

public class WantedEntry
{
    public string User { get; set; } = "";
    public string Label { get; set; } = "";
}

public class OverlayStateDto
{
    public bool Active { get; set; }
    public long EventId { get; set; }
    public string User { get; set; } = "";
    public string Platform { get; set; } = "";
    public string Result { get; set; } = "";      // "success" | "fail"
    public bool Crit { get; set; }
    public string Crime { get; set; } = "";
    public string Tier { get; set; } = "";
    public long Amount { get; set; }
    public long Balance { get; set; }
    public long Strikes { get; set; }
    public long Streak { get; set; }
    public int MaxStrikes { get; set; }
    public int StreakThreshold { get; set; }
    public int CooldownMin { get; set; }
    public int HoldSec { get; set; }
    public long ExpiresAtMs { get; set; }
    public string Card { get; set; } = "";
    public string Banner { get; set; } = "";
    public string Event { get; set; } = "";
    public double Scale { get; set; } = 1.0;
    public double FontScale { get; set; } = 1.0;
    public bool Animations { get; set; } = true;
    public string TextColor { get; set; } = "#E2EAD4";
    public string PanelColor { get; set; } = "#040604";
    public string BorderColor { get; set; } = "#2BA61E";
    public string SuccessColor { get; set; } = "#CCCD25";
    public string DangerColor { get; set; } = "#946606";
    public string AccentColor { get; set; } = "#8FD8E8";
    public List<WantedEntry> MostWanted { get; set; } = new List<WantedEntry>();
}

// ---------------------------------------------------------------------------
//  The action
// ---------------------------------------------------------------------------

public class CPHInline
{
    // Real !crime command ID (Streamer.bot). Re-paste if the command is recreated.
    private const string CrimeCommandId = "3c9d0a03-1e2c-466c-9b83-4e3dd8d5180a"; // !crime

    private const string UserNameArg = "userName";
    private const string UserIdArg = "userId";
    private const string TwitchPlatform = "twitch";
    private const string YoutubePlatform = "youtube";
    private const string KickPlatform = "kick";
    private const string DefaultPlatform = "twitch";

    // Per-user persisted vars. Platform is part of the key: Twitch and YouTube
    // economies never mix.
    private const string CooldownVar = "crm_cooldown";     // long: UTC ticks, "not before" timestamp
    private const string StrikesVar = "crm_strikes";       // long
    private const string StrikeTsVar = "crm_strike_ts";    // long: UTC ticks of the last failure
    private const string StreakVar = "crm_streak";         // long
    private const string EarnedVar = "crm_earned";         // long: lifetime points won
    private const string FinedVar = "crm_fined";           // long: lifetime points lost to fines
    private const string ArrestsVar = "crm_arrests";       // long
    private const string BestStreakVar = "crm_beststreak"; // long
    private const string GamesVar = "crm_games";           // long

    private Settings _cfg;
    private FlavorData _flavor = new FlavorData();

    private PendingEvent _pending;
    private DateTime _pendingExpires = DateTime.MinValue;

    private static readonly JsonSerializerSettings AssetJsonSettings = new JsonSerializerSettings
    {
        ContractResolver = new Newtonsoft.Json.Serialization.CamelCasePropertyNamesContractResolver()
    };

    private class PendingEvent
    {
        public long Id;
        public string User = "";
        public string Platform = "";
        public string Result = "";
        public bool Crit;
        public string Crime = "";
        public string Tier = "";
        public long Amount;
        public long Balance;
        public long Strikes;
        public long PreResetStrikes;
        public long Streak;
        public int MaxStrikes;
        public int StreakThreshold;
        public int CooldownMin;
        public string Card = "";
        public string Banner = "";
        public string Event = "";
    }

    // ---------------------------------------------------------------------
    //  Entry point
    // ---------------------------------------------------------------------

    public bool Execute()
    {
        try
        {
            _cfg = Settings.Load();
            LoadCurrencySettings();
            // Install before load: on the very first run the flavor file does not
            // exist yet, and LoadFlavor would otherwise cache an empty set and the
            // first crime would go out with a blank banner.
            EnsureOverlayAsset();
            EnsureFlavorAsset();
            EnsureLeaderboardAsset();
            LoadFlavor();

            // Flip a stale event off. The overlay hides itself on expiresAtMs,
            // but the state file should not keep claiming "active" forever.
            WriteOverlayState();

            // Keep Streamer.bot's native cooldown UX in step with settings. This
            // is a convenience only — the per-user var below is authoritative,
            // because it is what carries the doubled-cooldown penalty.
            CPH.CommandSetGlobalCooldownDuration(CrimeCommandId, _cfg.GlobalCooldown);
            CPH.CommandSetUserCooldownDuration(CrimeCommandId, _cfg.UserCooldown);

            if (!CPH.TryGetArg("commandId", out string commandId) || string.IsNullOrEmpty(commandId))
                return false;

            string platform = PlatformHelper.DeterminePlatform(this);
            if (!IsPlatformEnabled(platform))
            {
                SendPlatformMessage(platform, _cfg.MsgPlatformDisabled);
                return false;
            }

            CPH.TryGetArg(UserNameArg, out string userName); userName ??= "";
            CPH.TryGetArg(UserIdArg, out string userId); userId ??= "";
            if (string.IsNullOrWhiteSpace(userName) && string.IsNullOrWhiteSpace(userId))
                return false;

            if (IsBlockedUser(userId, userName, platform)) return true;

            if (!_cfg.Enabled)
            {
                SendPlatformMessage(platform, Fill(_cfg.MsgDisabled, "user", userName));
                return false;
            }

            // Streamer.bot native cooldown leftover (the command fired but the
            // native gate still has time on it). The user var may disagree —
            // when it does, the user var wins on the next attempt.
            double globalLeft = 0, userLeft = 0;
            CPH.TryGetArg("globalCooldownLeft", out globalLeft);
            CPH.TryGetArg("userCooldownLeft", out userLeft);
            if (globalLeft > 0 || userLeft > 0)
            {
                SendCooldownMessage(platform, userName, globalLeft, userLeft);
                return false;
            }

            if (commandId != CrimeCommandId) return false;

            return HandleCrime(platform, userName, userId);
        }
        catch (Exception ex)
        {
            LogError("Execute error: " + ex.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------------
    //  The game
    // ---------------------------------------------------------------------

    private bool HandleCrime(string platform, string userName, string userId)
    {
        try
        {
            DateTime now = DateTime.UtcNow;

            // --- 1. cooldown gate (authoritative) ---
            long notBeforeTicks = GetUserVar<long>(platform, userId, CooldownVar);
            if (notBeforeTicks > 0)
            {
                var notBefore = new DateTime(notBeforeTicks, DateTimeKind.Utc);
                double minsLeft = (notBefore - now).TotalMinutes;
                if (minsLeft > 0)
                {
                    SendPlatformMessage(platform, CooldownMessage(userName, minsLeft));
                    return false;
                }
            }

            // --- 2. strike decay (time, not success) ---
            long strikes = GetUserVar<long>(platform, userId, StrikesVar);
            long strikeTs = GetUserVar<long>(platform, userId, StrikeTsVar);
            if (strikes > 0 && strikeTs > 0)
            {
                double days = (now - new DateTime(strikeTs, DateTimeKind.Utc)).TotalDays;
                if (days >= _cfg.StrikeDecayDays)
                {
                    strikes = 0;
                    SetUserVar(platform, userId, StrikesVar, 0L);
                }
            }

            // --- 3. pick tier + crime ---
            CrimeTier tier = PickTier();
            CrimeDef crime = PickCrime(tier);
            if (tier == null || crime == null)
            {
                LogError("Crime table is empty — check CRM-Settings.json.");
                return false;
            }

            // --- 4. the roll ---
            bool isAddicted = IsAddictedUser(userName, platform, userId);
            double successRate = tier.SuccessRate * (isAddicted ? _cfg.AddictedMultiplier : 1.0);
            if (successRate < 0) successRate = 0;
            if (successRate > 100) successRate = 100;

            int roll = CPH.Between(1, 100);
            bool success = roll <= successRate;

            long balance = GetPoints(platform, userId);
            long streak = GetUserVar<long>(platform, userId, StreakVar);
            long amount = 0;
            bool crit = false;
            bool maxed = false;
            // Dynamic cooldown: recent arrests lengthen the wait, a hot streak
            // shortens it. Both read the state from before this attempt.
            int cooldownMinutes = DynamicCooldownMinutes(strikes, streak);
            long newBal = balance;
            // The rap-sheet bust resets the counter; the card still needs to show
            // the full rap sheet, so keep the pre-reset count for the overlay.
            long preResetStrikes = strikes;
            // A random event may bend the payout or the fine. Rolled once per crime.
            CrimeEvent evt = RollEvent(success ? "success" : "fail");

            if (success)
            {
                amount = BetweenLong(tier.RewardMin, tier.RewardMax);
                if (evt != null) amount = (long)Math.Floor(amount * evt.Multiplier);
                if (RollChance(_cfg.CritSuccessChance))
                {
                    crit = true;
                    amount = (long)Math.Floor(amount * _cfg.CritMultiplier);
                }
                if (amount < 1) amount = 1;

                newBal = balance + amount;
                if (!_cfg.FreeGame) SetUserPoints(platform, userId, newBal);

                streak += 1;
                long bestStreak = Math.Max(GetUserVar<long>(platform, userId, BestStreakVar), streak);
                SetUserVar(platform, userId, StreakVar, streak);
                SetUserVar(platform, userId, BestStreakVar, bestStreak);
                if (!_cfg.FreeGame)
                {
                    SetUserVar(platform, userId, EarnedVar, GetUserVar<long>(platform, userId, EarnedVar) + amount);
                }
                SetUserVar(platform, userId, GamesVar, GetUserVar<long>(platform, userId, GamesVar) + 1);

                SendPlatformMessage(platform, Fill(crit ? _cfg.MsgCritSuccess : _cfg.MsgSuccess,
                    "user", userName, "crime", crime.SuccessText, "amount", FormatNumber(amount),
                    "balance", FormatNumber(newBal), "strikes", strikes.ToString(CultureInfo.InvariantCulture),
                    "streak", streak.ToString(CultureInfo.InvariantCulture), "tier", tier.Name,
                    "points", _cfg.PointsVarName,
                    "event", evt != null ? " " + evt.Text : ""));

                if (streak >= _cfg.StreakAnnounceThreshold && _cfg.StreakAnnounceThreshold > 0)
                {
                    SendPlatformMessage(platform, Fill(_cfg.MsgStreak,
                        "user", userName, "streak", streak.ToString(CultureInfo.InvariantCulture)));
                }
            }
            else
            {
                // Strikes increment first so "3 strikes" lands on the 1.75x step.
                strikes += 1;
                preResetStrikes = strikes;
                amount = BetweenLong(tier.FineMin, tier.FineMax);
                double mult = 1.0 + _cfg.StrikeFineMultiplier * strikes;
                amount = (long)Math.Floor(amount * mult);
                if (evt != null) amount = (long)Math.Floor(amount * evt.Multiplier);

                if (RollChance(_cfg.CritFailChance))
                {
                    crit = true;
                    amount = (long)Math.Floor(amount * _cfg.CritMultiplier);
                }

                // The fine is paid from the balance: it can never be larger than
                // what the player holds, so the reported fine is what was taken.
                if (_cfg.ClampBalanceAtZero && amount > balance) amount = balance;
                newBal = balance - amount;
                if (newBal < 0 && _cfg.ClampBalanceAtZero) newBal = 0;
                if (!_cfg.FreeGame) SetUserPoints(platform, userId, newBal);

                maxed = _cfg.MaxStrikes > 0 && strikes >= _cfg.MaxStrikes;
                if (maxed)
                {
                    // Rap sheet: the fine is paid, the cooldown doubles, and the
                    // counter resets — the record follows you, but it starts over.
                    strikes = 0;
                    cooldownMinutes *= 2;
                }

                SetUserVar(platform, userId, StrikesVar, strikes);
                SetUserVar(platform, userId, StrikeTsVar, now.Ticks);
                SetUserVar(platform, userId, StreakVar, 0L);
                SetUserVar(platform, userId, ArrestsVar, GetUserVar<long>(platform, userId, ArrestsVar) + 1);
                if (!_cfg.FreeGame)
                {
                    SetUserVar(platform, userId, FinedVar, GetUserVar<long>(platform, userId, FinedVar) + amount);
                }
                SetUserVar(platform, userId, GamesVar, GetUserVar<long>(platform, userId, GamesVar) + 1);

                SendPlatformMessage(platform, Fill(crit ? _cfg.MsgCritFail : _cfg.MsgFail,
                    "user", userName, "crime", crime.ActionText, "amount", FormatNumber(amount),
                    "balance", FormatNumber(newBal), "strikes", strikes.ToString(CultureInfo.InvariantCulture),
                    "streak", "0", "tier", tier.Name, "points", _cfg.PointsVarName,
                    "event", evt != null ? " " + evt.Text : ""));

                if (maxed)
                {
                    SendPlatformMessage(platform, Fill(_cfg.MsgMaxStrikes,
                        "user", userName, "strikes", _cfg.MaxStrikes.ToString(CultureInfo.InvariantCulture)));
                }
            }

            // --- 5. cooldown stamp ---
            SetUserVar(platform, userId, CooldownVar, now.AddMinutes(cooldownMinutes).Ticks);

            // --- 6. overlay event (leaderboard first, so the ticker is current) ---
            WriteLeaderboard(platform, userName, userId);

            RaiseEvent(platform, userName, success ? "success" : "fail", crit,
                success ? crime.SuccessText : crime.ActionText, tier.Name, amount, newBal,
                strikes, preResetStrikes, streak, cooldownMinutes,
                _cfg.MaxStrikes, _cfg.StreakAnnounceThreshold, evt != null ? evt.Text : "");

            LogAction(success ? "SUCCESS" : "FAIL", userName, platform, crime.Name, amount, strikes, streak);
            return true;
        }
        catch (Exception ex)
        {
            LogError("HandleCrime error: " + ex.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------------
    //  Random picks
    // ---------------------------------------------------------------------

    private CrimeTier PickTier()
    {
        var tiers = _cfg.Tiers ?? new List<CrimeTier>();
        if (tiers.Count == 0) return null;

        long total = 0;
        foreach (var t in tiers) total += Math.Max(0, t.Weight);
        if (total <= 0) return tiers[CPH.Between(0, tiers.Count - 1)];

        long pick = CPH.Between(0, (int)Math.Min(int.MaxValue, total) - 1);
        long acc = 0;
        foreach (var t in tiers)
        {
            acc += Math.Max(0, t.Weight);
            if (pick < acc) return t;
        }
        return tiers[tiers.Count - 1];
    }

    private CrimeDef PickCrime(CrimeTier tier)
    {
        if (tier == null) return null;
        var pool = (_cfg.Crimes ?? new List<CrimeDef>())
            .Where(c => string.Equals(c.Tier, tier.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (pool.Count == 0) pool = _cfg.Crimes ?? new List<CrimeDef>();
        if (pool.Count == 0) return null;
        return pool[CPH.Between(0, pool.Count - 1)];
    }

    /// <summary>
    /// Rolls the event chance, then a weighted event among those matching the
    /// outcome. Returns null when no event fires for this crime.
    /// </summary>
    private CrimeEvent RollEvent(string outcome)
    {
        if (!RollChance(_cfg.EventChance)) return null;

        var pool = (_cfg.Events ?? new List<CrimeEvent>())
            .Where(e => e != null && e.Weight > 0
                && string.Equals(e.Outcome, outcome, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (pool.Count == 0) return null;

        long total = 0;
        foreach (var e in pool) total += e.Weight;
        long pick = CPH.Between(0, (int)Math.Min(int.MaxValue, total) - 1);
        long acc = 0;
        foreach (var e in pool)
        {
            acc += e.Weight;
            if (pick < acc) return e;
        }
        return pool[pool.Count - 1];
    }

    /// <summary>
    /// Base cooldown, lengthened by each active strike and shortened by each
    /// success past the streak threshold. Never below MinCooldownMinutes.
    /// The rap-sheet doubling is applied separately, on the failure that trips it.
    /// </summary>
    private int DynamicCooldownMinutes(long strikes, long streak)
    {
        long minutes = _cfg.CooldownMinutes;
        minutes += Math.Max(0, strikes) * _cfg.CaughtCooldownPenaltyMinutes;

        long threshold = Math.Max(1, _cfg.StreakAnnounceThreshold);
        if (streak >= threshold)
            minutes -= (streak - threshold + 1) * _cfg.HotStreakCooldownCutMinutes;

        if (minutes < _cfg.MinCooldownMinutes) minutes = _cfg.MinCooldownMinutes;
        return (int)Math.Max(0, minutes);
    }

    private bool RollChance(double chance)
    {
        if (chance <= 0) return false;
        if (chance >= 1) return true;
        return CPH.Between(1, 100) <= (int)Math.Round(chance * 100);
    }

    private long BetweenLong(long min, long max)
    {
        if (max <= min) return min;
        int lo = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, min));
        int hi = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, max));
        if (hi <= lo) return min;
        return CPH.Between(lo, hi);
    }

    // ---------------------------------------------------------------------
    //  Cooldown messaging
    // ---------------------------------------------------------------------

    private string CooldownMessage(string userName, double minsLeft)
    {
        string time;
        if (minsLeft < 1.5)
        {
            int secs = Math.Max(1, (int)Math.Ceiling(minsLeft * 60));
            time = secs + (secs == 1 ? " second" : " seconds");
        }
        else
        {
            int mins = (int)Math.Ceiling(minsLeft);
            time = mins + (mins == 1 ? " minute" : " minutes");
        }
        return Fill(_cfg.MsgCooldown, "user", userName, "time", time);
    }

    // ---------------------------------------------------------------------
    //  Overlay event + state
    // ---------------------------------------------------------------------

    private void RaiseEvent(string platform, string user, string result, bool crit,
        string crimeText, string tier, long amount, long balance, long strikes, long preResetStrikes,
        long streak, int cooldownMinutes, int maxStrikes, int streakThreshold, string eventText)
    {
        try
        {
            var now = DateTime.UtcNow;
            _pending = new PendingEvent
            {
                Id = now.Ticks,
                User = user,
                Platform = platform,
                Result = result,
                Crit = crit,
                Crime = crimeText,
                Tier = tier,
                Amount = amount,
                Balance = balance,
                Strikes = strikes,
                PreResetStrikes = preResetStrikes,
                Streak = streak,
                MaxStrikes = maxStrikes,
                StreakThreshold = streakThreshold,
                CooldownMin = cooldownMinutes,
                Card = BuildPoster(user, crimeText, tier, PosterWidth),
                Banner = SelectBanner(result, crit),
                Event = eventText ?? ""
            };
            _pendingExpires = now.AddSeconds(Math.Max(1, _cfg.OverlayHoldSec));
            WriteOverlayState();
        }
        catch (Exception ex)
        {
            LogError("RaiseEvent error: " + ex.Message);
        }
    }

    private string SelectBanner(string result, bool crit)
    {
        if (_flavor == null) return "";
        if (result == "success") return crit ? _flavor.CritSuccess : _flavor.Success;
        return crit ? _flavor.CritFail : _flavor.Fail;
    }

    private void WriteOverlayState()
    {
        try
        {
            var now = DateTime.UtcNow;
            bool active = _pending != null && now < _pendingExpires;

            var state = new OverlayStateDto
            {
                Active = active,
                EventId = active ? _pending.Id : 0,
                User = active ? _pending.User : "",
                Platform = active ? _pending.Platform : "",
                Result = active ? _pending.Result : "",
                Crit = active && _pending.Crit,
                Crime = active ? _pending.Crime : "",
                Tier = active ? _pending.Tier : "",
                Amount = active ? _pending.Amount : 0,
                Balance = active ? _pending.Balance : 0,
                Strikes = active ? _pending.PreResetStrikes : 0,
                Streak = active ? _pending.Streak : 0,
                MaxStrikes = active ? _pending.MaxStrikes : 0,
                StreakThreshold = active ? _pending.StreakThreshold : 3,
                CooldownMin = active ? _pending.CooldownMin : 0,
                HoldSec = _cfg.OverlayHoldSec,
                ExpiresAtMs = active ? new DateTimeOffset(_pendingExpires).ToUnixTimeMilliseconds() : 0,
                Card = active ? _pending.Card : "",
                Banner = active ? _pending.Banner : "",
                Event = active ? _pending.Event : "",
                Scale = _cfg.OverlayScale,
                FontScale = _cfg.OverlayFontScale,
                Animations = _cfg.OverlayAnimationsEnabled,
                TextColor = _cfg.OverlayTextColor,
                PanelColor = _cfg.OverlayPanelColor,
                BorderColor = _cfg.OverlayBorderColor,
                SuccessColor = _cfg.OverlaySuccessColor,
                DangerColor = _cfg.OverlayDangerColor,
                AccentColor = ResolveAccent(_cfg.OverlayAccentColor, _cfg.OverlayBorderColor, _cfg.OverlayTextColor),
                MostWanted = ReadTopWanted(3)
            };

            WriteAtomic(_cfg.GetOverlayStatePath(), JsonConvert.SerializeObject(state, AssetJsonSettings));
        }
        catch (Exception ex)
        {
            LogError("WriteOverlayState error: " + ex.Message);
        }
    }

    private List<WantedEntry> ReadTopWanted(int count)
    {
        var result = new List<WantedEntry>();
        try
        {
            string path = _cfg.GetLeaderboardPath();
            if (!File.Exists(path)) return result;
            var entries = JsonConvert.DeserializeObject<List<LeaderboardEntry>>(File.ReadAllText(path))
                          ?? new List<LeaderboardEntry>();
            foreach (var e in entries.OrderByDescending(x => x.Earned).Take(count))
            {
                result.Add(new WantedEntry
                {
                    User = e.User,
                    Label = FormatNumber(e.Earned) + " " + _cfg.PointsVarName
                });
            }
        }
        catch (Exception) { }
        return result;
    }

    // ---------------------------------------------------------------------
    //  ASCII wanted poster
    // ---------------------------------------------------------------------

    // The poster frame is sized to the card's real character capacity, not a
    // token 28: the card is 620px wide with a 15px monospace face, so its
    // content box holds ~64 characters and a 56-column frame fills ~87% of it.
    private const int PosterWidth = 56;

    private static string BuildPoster(string user, string crime, string tier, int width)
    {
        var sb = new StringBuilder();
        string frame = new string('=', width);
        string dash = new string('-', width);
        sb.AppendLine("+" + frame + "+");
        sb.AppendLine("|" + PadCenter("* * *  WANTED  * * *", width) + "|");
        sb.AppendLine("|" + dash + "|");
        foreach (var line in Wrap("ROBBER   " + user, width)) sb.AppendLine("|" + PadRight(line, width) + "|");
        foreach (var line in Wrap("CRIME    " + crime, width)) sb.AppendLine("|" + PadRight(line, width) + "|");
        foreach (var line in Wrap("TIER     " + tier, width)) sb.AppendLine("|" + PadRight(line, width) + "|");
        sb.AppendLine("|" + dash + "|");
        sb.AppendLine("+" + frame + "+");
        return sb.ToString().TrimEnd();
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var words = (text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var cur = new StringBuilder();
        foreach (var w in words)
        {
            // A single word wider than the frame is hard-split rather than
            // truncated, so a long username can never clip the poster.
            string word = w;
            while (word.Length > width)
            {
                if (cur.Length > 0) { lines.Add(cur.ToString()); cur.Clear(); }
                lines.Add(word.Substring(0, width));
                word = word.Substring(width);
            }
            if (cur.Length == 0) { cur.Append(word); continue; }
            if (cur.Length + 1 + word.Length <= width) { cur.Append(' ').Append(word); }
            else { lines.Add(cur.ToString()); cur.Clear(); cur.Append(word); }
        }
        if (cur.Length > 0) lines.Add(cur.ToString());
        if (lines.Count == 0) lines.Add("");
        return lines;
    }

    private static string PadRight(string text, int width)
    {
        if (text == null) text = "";
        return text.Length >= width ? text.Substring(0, width) : text + new string(' ', width - text.Length);
    }

    private static string PadCenter(string text, int width)
    {
        if (text == null) text = "";
        if (text.Length >= width) return text.Substring(0, width);
        int left = (width - text.Length) / 2;
        int right = width - text.Length - left;
        return new string(' ', left) + text + new string(' ', right);
    }

    // ---------------------------------------------------------------------
    //  Leaderboard
    // ---------------------------------------------------------------------

    private void WriteLeaderboard(string platform, string user, string userId)
    {
        try
        {
            string path = _cfg.GetLeaderboardPath();
            List<LeaderboardEntry> entries;
            try { entries = JsonConvert.DeserializeObject<List<LeaderboardEntry>>(File.ReadAllText(path)) ?? new List<LeaderboardEntry>(); }
            catch { entries = new List<LeaderboardEntry>(); }

            var existing = entries.FirstOrDefault(e => e.UserId == userId && e.Platform == platform);
            if (existing == null)
            {
                entries.Add(new LeaderboardEntry
                {
                    User = user,
                    Platform = platform,
                    UserId = userId,
                    Earned = GetUserVar<long>(platform, userId, EarnedVar),
                    Fined = GetUserVar<long>(platform, userId, FinedVar),
                    Arrests = GetUserVar<long>(platform, userId, ArrestsVar),
                    BestStreak = GetUserVar<long>(platform, userId, BestStreakVar),
                    Games = GetUserVar<long>(platform, userId, GamesVar)
                });
            }
            else
            {
                existing.User = user;
                existing.Earned = GetUserVar<long>(platform, userId, EarnedVar);
                existing.Fined = GetUserVar<long>(platform, userId, FinedVar);
                existing.Arrests = GetUserVar<long>(platform, userId, ArrestsVar);
                existing.BestStreak = GetUserVar<long>(platform, userId, BestStreakVar);
                existing.Games = GetUserVar<long>(platform, userId, GamesVar);
            }

            entries = entries.OrderByDescending(e => e.Earned)
                .ThenByDescending(e => e.BestStreak)
                .ThenByDescending(e => e.Arrests)
                .ThenBy(e => e.User, StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();

            WriteAtomic(path, JsonConvert.SerializeObject(entries, Formatting.Indented, AssetJsonSettings));
        }
        catch (Exception ex)
        {
            LogError("WriteLeaderboard error: " + ex.Message);
        }
    }

    // ---------------------------------------------------------------------
    //  Overlay + flavor assets
    // ---------------------------------------------------------------------

    private const int OverlayAssetVersion = 5;
    private static string _overlayAssetCheckedPath = null;

    private void EnsureOverlayAsset()
    {
        try
        {
            string htmlPath = _cfg.GetOverlayHtmlPath();
            bool alreadyChecked = string.Equals(_overlayAssetCheckedPath, htmlPath, StringComparison.OrdinalIgnoreCase);
            if (alreadyChecked && File.Exists(htmlPath)) return;

            _overlayAssetCheckedPath = htmlPath;

            if (!File.Exists(htmlPath))
            {
                File.WriteAllText(htmlPath, OverlayAssets.HtmlTemplate, Encoding.UTF8);
                LogInfo("Overlay file installed at " + htmlPath);
                return;
            }

            int existingVersion = ReadOverlayVersion(File.ReadAllText(htmlPath));
            if (existingVersion >= OverlayAssetVersion) return;

            string backupPath = htmlPath + ".v" + existingVersion + ".bak";
            try { File.Copy(htmlPath, backupPath, true); }
            catch (Exception copyEx) { LogError("Overlay backup failed: " + copyEx.Message); }

            File.WriteAllText(htmlPath, OverlayAssets.HtmlTemplate, Encoding.UTF8);
            LogInfo("Overlay upgraded from v" + existingVersion + " to v" + OverlayAssetVersion + ".");
        }
        catch (Exception ex)
        {
            LogError("EnsureOverlayAsset error: " + ex.Message);
        }
    }

    private static int ReadOverlayVersion(string html)
    {
        var match = System.Text.RegularExpressions.Regex.Match(html ?? "", @"crm-overlay-version:\s*(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out int version) ? version : 0;
    }

    private void EnsureFlavorAsset()
    {
        try
        {
            string path = _cfg.GetFlavorPath();
            if (File.Exists(path))
            {
                // Keep the derived title in step with the live settings without
                // clobbering hand-edited cards.
                try
                {
                    var existing = JsonConvert.DeserializeObject<FlavorData>(File.ReadAllText(path));
                    if (existing != null && string.IsNullOrEmpty(existing.Title))
                    {
                        existing.Title = DefaultTitle();
                        File.WriteAllText(path, JsonConvert.SerializeObject(existing, Formatting.Indented, AssetJsonSettings), Encoding.UTF8);
                    }
                }
                catch { }
                return;
            }

            File.WriteAllText(path, DefaultFlavorJson(), Encoding.UTF8);
            LogInfo("Flavor file installed at " + path);
        }
        catch (Exception ex)
        {
            LogError("EnsureFlavorAsset error: " + ex.Message);
        }
    }

    private void EnsureLeaderboardAsset()
    {
        try
        {
            string path = _cfg.GetLeaderboardPath();
            if (File.Exists(path)) return;
            File.WriteAllText(path, "[]", Encoding.UTF8);
        }
        catch (Exception ex)
        {
            LogError("EnsureLeaderboardAsset error: " + ex.Message);
        }
    }

    private void LoadFlavor()
    {
        try
        {
            string path = _cfg.GetFlavorPath();
            _flavor = File.Exists(path)
                ? JsonConvert.DeserializeObject<FlavorData>(File.ReadAllText(path)) ?? new FlavorData()
                : new FlavorData();
        }
        catch (Exception ex)
        {
            LogError("LoadFlavor error: " + ex.Message);
            _flavor = new FlavorData();
        }
    }

    private static string DefaultTitle() => "C R I M E";

    // --- DREAMGLASS accent derivation -------------------------------------
    // The aqua accent is derived from the configured border colour when the
    // setting is left empty: lift it toward white so the wash stays airy, then
    // cool it (pull red and green down, push blue up) so a leaf-green border
    // reads as sky rather than lime. Every dreamy tint in the overlay is then
    // computed in JS from this hex plus the other configured hexes.

    private static string ResolveAccent(string configured, string borderHex, string textHex)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var trimmed = configured.Trim();
            if (trimmed.StartsWith("#", StringComparison.Ordinal) && trimmed.Length >= 7)
                return trimmed.Substring(0, 7);
            return trimmed;
        }

        try
        {
            HexToRgb(borderHex, out int br, out int bg, out int bb);
            HexToRgb(textHex, out int tr, out int tg, out int tb);

            // Lift the border toward white so the wash stays airy ...
            int r = (int)Math.Round(br + (255 - br) * 0.50);
            int g = (int)Math.Round(bg + (255 - bg) * 0.50);
            int b = (int)Math.Round(bb + (255 - bb) * 0.50);
            // ... blend toward the text colour so the aqua carries some cool
            // white ...
            r = (int)Math.Round(r + (tr - r) * 0.55);
            g = (int)Math.Round(g + (tg - g) * 0.55);
            b = (int)Math.Round(b + (tb - b) * 0.55);
            // ... then cool it: pull red down, push blue up, so a leaf-green
            // border reads as sky rather than lime.
            r = (int)(r * 0.78);
            g = (int)(g * 0.95);
            b = Math.Min(255, (int)(b + (255 - b) * 0.55));

            return "#" + r.ToString("X2", CultureInfo.InvariantCulture)
                       + g.ToString("X2", CultureInfo.InvariantCulture)
                       + b.ToString("X2", CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return "#98D6E3";
        }
    }

    private static void HexToRgb(string hex, out int r, out int g, out int b)
    {
        string h = (hex ?? "").Trim().Replace("#", "");
        if (h.Length == 3) h = new string(new[] { h[0], h[0], h[1], h[1], h[2], h[2] });
        if (h.Length < 6) h = "2BA61E";
        r = int.Parse(h.Substring(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        g = int.Parse(h.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        b = int.Parse(h.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
    }

    private static string DefaultFlavorJson()
    {
        // Voluminous: the same 56-column frame as the poster, so a fresh install
        // has the banner and the poster speaking the same visual language.
        // flavor.json is user-editable — deleting it regenerates these defaults.
        string frame = new string('=', PosterWidth);
        var flavor = new FlavorData
        {
            Title = DefaultTitle(),
            Wanted = "+" + frame + "+\n|" + PadCenter("* * *  WANTED  * * *", PosterWidth) + "|\n|" + PadCenter("DEAD OR ALIVE", PosterWidth) + "|\n+" + frame + "+",
            Success = "+" + frame + "+\n|" + PadRight("  C L E A N   G E T A W A Y", PosterWidth) + "|\n|" + PadRight("  The take is yours.", PosterWidth) + "|\n+" + frame + "+",
            Fail = "+" + frame + "+\n|" + PadRight("  B U S T E D", PosterWidth) + "|\n|" + PadRight("  The fine is paid.", PosterWidth) + "|\n+" + frame + "+",
            CritSuccess = "+" + frame + "+\n|" + PadRight("  C R I T I C A L !", PosterWidth) + "|\n|" + PadRight("  A perfect crime.", PosterWidth) + "|\n+" + frame + "+",
            CritFail = "+" + frame + "+\n|" + PadRight("  W O R S T   C A S E", PosterWidth) + "|\n|" + PadRight("  The law was waiting.", PosterWidth) + "|\n+" + frame + "+"
        };
        return JsonConvert.SerializeObject(flavor, Formatting.Indented, AssetJsonSettings);
    }

    // ---------------------------------------------------------------------
    //  Platform + points plumbing
    // ---------------------------------------------------------------------

    public static class PlatformHelper
    {
        public const string Default = "twitch";

        private static readonly Dictionary<string, string> _rawToPlatform = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "twitch", "twitch" }, { "youtube", "youtube" }, { "kick", "kick" },
            { "commandtriggered", "twitch" }
        };

        public static string DeterminePlatform(CPHInline self)
        {
            string[] keys = { "commandSource", "eventSource", "__source", "source" };
            foreach (var key in keys)
            {
                if (self.CPH.TryGetArg(key, out string raw) && !string.IsNullOrEmpty(raw))
                {
                    if (_rawToPlatform.TryGetValue(raw, out var plat)) return plat;
                    break;
                }
            }
            if (self.CPH.TryGetArg("eventType", out string fromEvent) && !string.IsNullOrEmpty(fromEvent)
                && _rawToPlatform.TryGetValue(fromEvent.ToLowerInvariant(), out var mapped))
                return mapped;
            return Default;
        }
    }

    private bool IsPlatformEnabled(string platform)
    {
        return platform switch
        {
            TwitchPlatform => _cfg.TwitchEnabled,
            YoutubePlatform => _cfg.YouTubeEnabled,
            KickPlatform => _cfg.KickEnabled,
            _ => false
        };
    }

    internal void SendPlatformMessage(string platform, string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        try
        {
            switch (platform)
            {
                case YoutubePlatform:
                    // Both SendYouTubeMessage and SendYouTubeMessageToLatestMonitored
                    // exist in v0.2.4. This one needs no broadcastId and matches the
                    // Hold The Line plumbing.
                    CPH.SendYouTubeMessageToLatestMonitored(message, _cfg.UseBot, true);
                    break;
                case KickPlatform:
                    CPH.SendKickMessage(message, _cfg.UseBot, true);
                    break;
                default:
                    if (_cfg.SendAction) CPH.SendAction(message, _cfg.UseBot, true);
                    else CPH.SendMessage(message, _cfg.UseBot, true);
                    break;
            }
        }
        catch (Exception ex)
        {
            LogError("SendPlatformMessage error (" + platform + "): " + ex.Message);
        }
    }

    private void SendCooldownMessage(string platform, string userName, double globalLeft, double userLeft)
    {
        string message = globalLeft > 0
            ? string.Format(_cfg.GlobalCooldownMsg, Math.Ceiling(globalLeft))
            : string.Format(_cfg.UserCooldownMsg, userName, Math.Ceiling(userLeft));

        try
        {
            switch (platform)
            {
                case YoutubePlatform: CPH.SendYouTubeMessageToLatestMonitored(message, _cfg.UseBotCD, true); break;
                case KickPlatform: CPH.SendKickMessage(message, _cfg.UseBotCD, true); break;
                default:
                    if (_cfg.SendActionCD) CPH.SendAction(message, _cfg.UseBotCD, true);
                    else CPH.SendMessage(message, _cfg.UseBotCD, true);
                    break;
            }
        }
        catch (Exception ex)
        {
            LogError("SendCooldownMessage error: " + ex.Message);
        }
    }

    private void LoadCurrencySettings()
    {
        try
        {
            string json = CPH.GetGlobalVar<string>("currency_ProductSettings", true);
            if (!string.IsNullOrWhiteSpace(json))
            {
                var currency = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
                if (currency.TryGetValue("pointsVar", out var pv) && !string.IsNullOrWhiteSpace(pv?.ToString()))
                    _cfg.PointsVariable = pv.ToString();
                if (currency.TryGetValue("pointsName", out var pn) && !string.IsNullOrWhiteSpace(pn?.ToString()))
                    _cfg.PointsVarName = pn.ToString();
                return;
            }

            string loyaltyVar = CPH.GetGlobalVar<string>("loyaltyPointsVariable", true);
            if (!string.IsNullOrWhiteSpace(loyaltyVar)) _cfg.PointsVariable = loyaltyVar;
            string loyaltyName = CPH.GetGlobalVar<string>("loyaltyPointsName", true);
            if (!string.IsNullOrWhiteSpace(loyaltyName)) _cfg.PointsVarName = loyaltyName;
        }
        catch (Exception ex)
        {
            LogError("LoadCurrencySettings error: " + ex.Message);
        }
    }

    internal long GetPoints(string platform, string uid)
    {
        try
        {
            return platform switch
            {
                YoutubePlatform => CPH.GetYouTubeUserVarById<long>(uid, _cfg.PointsVariable, true),
                KickPlatform => CPH.GetKickUserVarById<long>(uid, _cfg.PointsVariable, true),
                _ => CPH.GetTwitchUserVarById<long>(uid, _cfg.PointsVariable, true)
            };
        }
        catch (Exception ex)
        {
            LogError("GetPoints error for " + uid + " (" + platform + "): " + ex.Message);
            return 0;
        }
    }

    internal void SetUserPoints(string platform, string uid, long pts)
    {
        try
        {
            switch (platform)
            {
                case YoutubePlatform: CPH.SetYouTubeUserVarById(uid, _cfg.PointsVariable, pts, true); break;
                case KickPlatform: CPH.SetKickUserVarById(uid, _cfg.PointsVariable, pts, true); break;
                default: CPH.SetTwitchUserVarById(uid, _cfg.PointsVariable, pts, true); break;
            }
        }
        catch (Exception ex)
        {
            LogError("SetUserPoints error for " + uid + " (" + platform + "): " + ex.Message);
        }
    }

    internal T GetUserVar<T>(string platform, string uid, string name)
    {
        try
        {
            return platform switch
            {
                YoutubePlatform => CPH.GetYouTubeUserVarById<T>(uid, name, true),
                KickPlatform => CPH.GetKickUserVarById<T>(uid, name, true),
                _ => CPH.GetTwitchUserVarById<T>(uid, name, true)
            };
        }
        catch (Exception)
        {
            return default(T);
        }
    }

    internal void SetUserVar(string platform, string uid, string name, object value)
    {
        try
        {
            switch (platform)
            {
                case YoutubePlatform: CPH.SetYouTubeUserVarById(uid, name, value, true); break;
                case KickPlatform: CPH.SetKickUserVarById(uid, name, value, true); break;
                default: CPH.SetTwitchUserVarById(uid, name, value, true); break;
            }
        }
        catch (Exception ex)
        {
            LogError("SetUserVar " + name + " failed for " + uid + ": " + ex.Message);
        }
    }

    private static Streamer.bot.Plugin.Interface.Enums.Platform ToPlatformEnum(string platform)
    {
        switch ((platform ?? "").Trim().ToLowerInvariant())
        {
            case "youtube": return Streamer.bot.Plugin.Interface.Enums.Platform.YouTube;
            case "kick": return Streamer.bot.Plugin.Interface.Enums.Platform.Kick;
            case "trovo": return Streamer.bot.Plugin.Interface.Enums.Platform.Trovo;
            default: return Streamer.bot.Plugin.Interface.Enums.Platform.Twitch;
        }
    }

    private bool IsBlockedUser(string uid, string userName, string platform)
    {
        if (!string.IsNullOrWhiteSpace(_cfg.BlockedUsers) && !string.IsNullOrWhiteSpace(userName))
        {
            var names = _cfg.BlockedUsers.Split(',').Select(x => x.Trim().TrimStart('@')).Where(x => x.Length > 0);
            if (names.Any(u => string.Equals(u, userName, StringComparison.OrdinalIgnoreCase)))
            {
                LogInfo("User '" + userName + "' blocked by the Blocked Users list.");
                return true;
            }
        }

        if (!string.IsNullOrWhiteSpace(_cfg.BlockedGroups))
        {
            var groups = _cfg.BlockedGroups.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0);
            foreach (var group in groups)
            {
                try
                {
                    if (CPH.UserIdInGroup(uid, ToPlatformEnum(platform), group))
                    {
                        LogInfo("User '" + userName + "' blocked by group '" + group + "'.");
                        return true;
                    }
                }
                catch (Exception) { }
            }
        }
        return false;
    }

    private bool IsAddictedUser(string userName, string platform, string uid)
    {
        // Back-compat: the old game's flat "addicted" user var, set elsewhere.
        try
        {
            string legacy = GetUserVar<string>(platform, uid, "addicted");
            if (!string.IsNullOrEmpty(legacy) && legacy.Equals("true", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        catch (Exception) { }

        if (!string.IsNullOrWhiteSpace(_cfg.AddictedUsers) && !string.IsNullOrWhiteSpace(userName))
        {
            var users = _cfg.AddictedUsers.Split(',').Select(x => x.Trim().TrimStart('@')).Where(x => x.Length > 0);
            if (users.Any(u => string.Equals(u, userName, StringComparison.OrdinalIgnoreCase))) return true;
        }

        if (!string.IsNullOrWhiteSpace(_cfg.AddictedGroups))
        {
            var groups = _cfg.AddictedGroups.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0);
            foreach (var group in groups)
            {
                try
                {
                    if (CPH.UserIdInGroup(uid, ToPlatformEnum(platform), group)) return true;
                }
                catch (Exception) { }
            }
        }
        return false;
    }

    // ---------------------------------------------------------------------
    //  Formatting + logging
    // ---------------------------------------------------------------------

    internal string Fill(string template, params string[] pairs)
    {
        if (string.IsNullOrEmpty(template)) return "";

        var sb = new StringBuilder(template);
        for (int i = 0; i + 1 < pairs.Length; i += 2)
            sb.Replace("{" + pairs[i] + "}", pairs[i + 1] ?? "");

        return sb.ToString();
    }

    internal string FormatNumber(long value)
    {
        string separator = string.IsNullOrEmpty(_cfg.NumberSeparator) ? "" : _cfg.NumberSeparator;
        var format = (NumberFormatInfo)CultureInfo.InvariantCulture.NumberFormat.Clone();
        format.NumberGroupSeparator = separator;
        format.NumberDecimalDigits = 0;
        return value.ToString("N", format);
    }

    internal string FormatSigned(long value) => (value > 0 ? "+" : value < 0 ? "-" : "") + FormatNumber(Math.Abs(value));

    internal void LogInfo(string message) { try { CPH.LogInfo("[CRM] " + message); } catch (Exception) { } }
    internal void LogError(string message) { try { CPH.LogError("[CRM] " + message); } catch (Exception) { } }

    internal void LogAction(string result, string user, string platform, string crime,
        long amount, long strikes, long streak)
    {
        LogInfo(result + " " + user + " (" + platform + ") " + crime + " amount=" + amount
            + " strikes=" + strikes + " streak=" + streak);

        if (_cfg != null && !_cfg.LogToFile) return;

        try
        {
            string dir = Settings.LogDirectory;
            Directory.CreateDirectory(dir);
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " | " + result + " | " + platform + " | " + user + " | " + crime
                + " | amount=" + amount + " | strikes=" + strikes + " | streak=" + streak
                + Environment.NewLine;
            File.AppendAllText(Settings.ActionLogPath, line, Encoding.UTF8);
        }
        catch (Exception) { }
    }

    // ---------------------------------------------------------------------
    //  Atomic write (copied from Hold The Line)
    // ---------------------------------------------------------------------

    private static readonly UTF8Encoding _utf8NoBom = new UTF8Encoding(false);

    private static void WriteAtomic(string path, string contents)
    {
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, contents, _utf8NoBom);

        // File.Replace is a true atomic replace and works on net48, unlike the
        // 3-arg File.Move. A reader holding the file open makes it throw; back
        // off and retry rather than falling back to a torn direct write.
        for (int attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
                return;
            }
            catch (IOException) { Thread.Sleep(15); }
            catch (UnauthorizedAccessException) { Thread.Sleep(15); }
        }

        // Last resort after repeated sharing violations: a direct overwrite. The
        // overlay tolerates a bad poll and keeps its last good frame, so the
        // worst case is one dropped frame, not a corrupted card.
        File.WriteAllText(path, contents, _utf8NoBom);
    }

    // ---------------------------------------------------------------------
    //  Embedded overlay template
    // ---------------------------------------------------------------------

    private static class OverlayAssets
    {
        public static readonly string HtmlTemplate = @"<!DOCTYPE html>
<!-- crm-overlay-version: 5 -->
<!--
  ============================================================================
  CRIME — OBS overlay  ·  DREAMGLASS theme (Frutiger Aero)
  ----------------------------------------------------------------------------
  What it is   Event overlay for the Streamer.bot chat game ""Crime"". Polls
               crime_state.json (500 ms) from the same folder. Fully
               transparent and inert while no crime is on screen; a dreamy
               glass police report slides in when a crime resolves and
               vanishes after the configured hold.

               The panel is in-page glass: layered alpha gradients, an inner
               glow, a specular top-light, drifting bokeh orbs and a slow
               sheen sweep. There is deliberately NO backdrop-filter blur —
               an OBS browser source only ever sees its own page, so a real
               blur would blur nothing but the page's own background. The
               dreamy read is built from gradients, glow and blur applied to
               in-page layers, so it works over any scene.

  OBS setup    Add a Browser source:
                 Width  = 1920
                 Height = 1080
                 Local file = C:\Streamer.bot\Chat Games\Crime\Overlay\crime_overlay.html

               The stage is a fixed 1920x1080 canvas scaled to the source
               size, so any source dimensions just work.

  URL params   (all work on file:// URLs in OBS)
                 ?position=left|center|right   anchor the card
                 ?debug=1                      corner badge: poll age + event id
                 ?demo=1                       scripted reel, no game needed

  Custom CSS   The streamer always gets the final say. Example — kill the
               whole ambient layer (wash + orbs + sheen) and keep the card:

                 #wash, .orb, #sheenwrap { display: none !important; }

               Example — heavier smoke on the card:

                 #card { --panel-hi: rgba(12,17,22,0.92) !important;
                         --panel-lo: rgba(12,17,22,0.80) !important; }

               Example — dim the ambient layer:

                 #wash { opacity: 0.35 !important; }
                 .orb  { opacity: 0.45 !important; }

  Version marker crm-overlay-version: 5   (bump + OverlayAssetVersion on the C# side)
  ============================================================================
-->
<!-- Crime — built on the architecture of aaskjer's Streamer.bot Battleship (https://github.com/aaskjer/Battleship-Game) -->
<html lang='en'>
<head>
<meta charset='UTF-8' />
<title>Crime</title>
<style>
/* === DREAMGLASS THEME ===
   Frutiger Aero glass: aqua light, cloud haze, bokeh orbs, specular top-light
   and a slow sheen sweep. The identity accents stay the channel's:
     Text      #E9EEF3  primary copy
     Border    #2BA61E  channel green — rules, pips, accent border
     Success   #CCCD25  chartreuse — clean getaway, hot streak
     Danger    #E0503C  arrest red-orange — bust, worst case
     Panel     #0C1116  smoked charcoal base
     Accent    derived  aqua/sky — every dreamy tint is COMPUTED from these
                          hexes at runtime (lighten / mix / cool), never
                          hardcoded.

   Layer 1 of the styling hierarchy. The derived tints are injected last in
   <head> (layer 3) from the state JSON.

   NOTE ON !important: these :root defaults are deliberately PLAIN
   declarations, not !important. An !important on a custom property cannot be
   overridden by an inline style, which would silently kill the settings echo
   (the palette would never follow CRM-Settings.json). Plain declarations let
   the echo win, exactly as OVERLAY_STANDARD §5's ""later wins"" requires.
   POSSESSED CRT (hold-the-line) keeps its own !important skin block. */
:root {
  --text: #E9EEF3;
  --panel-hi: rgba(14, 20, 25, 0.72);
  --panel-lo: rgba(12, 17, 22, 0.52);
  --accent: #8FD8E8;
  --gold: #CCCD25;
  --danger: #E0503C;
  --muted: #93A3B0;
  --glass-hairline: rgba(233, 238, 243, 0.20);
  --glass-highlight: rgba(233, 238, 243, 0.30);
  --read-glow: rgba(6, 10, 13, 0.85);
  --wash-a: rgba(143, 216, 232, 0.34);
  --wash-b: rgba(43, 166, 30, 0.20);
  --wash-hi: rgba(143, 216, 232, 0.22);
  --wash-lo: rgba(12, 17, 22, 0.30);
  --orb-a: rgba(191, 233, 242, 0.34);
  --orb-b: rgba(168, 224, 238, 0.26);
  --orb-c: rgba(214, 242, 248, 0.20);
  --orb-d: rgba(204, 205, 37, 0.22);
  --sheen: rgba(233, 238, 243, 0.16);
  --specular: rgba(233, 238, 243, 0.20);
  --card-glow: rgba(152, 214, 227, 0.12);
  --stage-bg: transparent;
}

html, body {
  margin: 0; padding: 0; background: transparent; overflow: hidden;
  font-family: 'Cascadia Mono', 'JetBrains Mono', 'Courier New', Courier, monospace;
  color: var(--text);
}

/* Fixed 1920x1080 stage, scaled to the source size (OVERLAY_STANDARD §4). */
#stage {
  position: absolute; left: 0; top: 0; width: 1920px; height: 1080px;
  transform-origin: 0 0;
}
#app { position: absolute; inset: 0; }

/* --- ambient: sky wash + drifting bokeh orbs, anchored behind the card --- */
#ambient {
  position: absolute; left: 40px; top: 44px; z-index: 1;
  width: 620px; height: 392px;
  pointer-events: none;
}
#wash {
  position: absolute; inset: -20%;
  background:
    radial-gradient(ellipse 60% 54% at 28% 22%, var(--wash-a), transparent 70%),
    radial-gradient(ellipse 56% 50% at 78% 80%, var(--wash-b), transparent 72%),
    linear-gradient(158deg, var(--wash-hi), var(--wash-lo));
  filter: blur(30px);
  opacity: 0; visibility: hidden;
  transition: opacity 900ms ease, visibility 0s linear 900ms;
}
#app.live #wash {
  opacity: 1; visibility: visible;
  transition: opacity 900ms ease, visibility 0s;
}

.orb {
  position: absolute; border-radius: 50%;
  filter: blur(44px);
  opacity: 0; visibility: hidden;
  transition: opacity 1100ms ease, visibility 0s linear 1100ms;
}
#app.live .orb {
  visibility: visible;
  transition: opacity 1100ms ease, visibility 0s;
}
.orb.o1 {
  width: 340px; height: 340px; left: -16%; top: -26%;
  background: radial-gradient(circle, var(--orb-a), transparent 68%);
  animation: drift1 44s ease-in-out infinite alternate;
}
.orb.o2 {
  width: 300px; height: 300px; left: 72%; top: 40%;
  background: radial-gradient(circle, var(--orb-b), transparent 68%);
  animation: drift2 52s ease-in-out infinite alternate;
}
.orb.o3 {
  width: 240px; height: 240px; left: 56%; top: -34%;
  background: radial-gradient(circle, var(--orb-c), transparent 68%);
  animation: drift3 38s ease-in-out infinite alternate;
}
.orb.o4 {
  width: 220px; height: 220px; left: -10%; top: 68%;
  background: radial-gradient(circle, var(--orb-d), transparent 68%);
  animation: drift4 48s ease-in-out infinite alternate;
}
#app.live .orb.o1 { opacity: 0.85; }
#app.live .orb.o2 { opacity: 0.70; }
#app.live .orb.o3 { opacity: 0.60; }
#app.live .orb.o4 { opacity: 0.50; }

/* Transform + opacity only: GPU-cheap, no layout thrash. */
@keyframes drift1 { from { transform: translate(0, 0) scale(1); } to { transform: translate(96px, 70px) scale(1.14); } }
@keyframes drift2 { from { transform: translate(0, 0) scale(1.06); } to { transform: translate(-110px, -64px) scale(0.94); } }
@keyframes drift3 { from { transform: translate(0, 0) scale(0.96); } to { transform: translate(-78px, 92px) scale(1.12); } }
@keyframes drift4 { from { transform: translate(0, 0) scale(1.08); } to { transform: translate(84px, -72px) scale(0.92); } }

/* --- the glass card --- */
#card {
  position: absolute; left: 40px; top: 44px; z-index: 40;
  width: 620px; max-width: calc(100% - 80px);
  min-height: 392px;
  box-sizing: border-box;
  padding: 14px 18px 12px;
  display: flex; flex-direction: column;
  background:
    linear-gradient(155deg, var(--panel-hi), var(--panel-lo));
  border: 1px solid var(--glass-hairline);
  border-radius: 20px;
  box-shadow:
    0 26px 62px rgba(0, 0, 0, 0.50),
    inset 0 1px 0 var(--glass-highlight),
    inset 0 -1px 0 rgba(0, 0, 0, 0.40),
    inset 0 0 46px var(--card-glow);
  opacity: 0; visibility: hidden;
  /* OverlayScale is real: the scale is composed with the slide transform, and
     the origin is per-anchor so the card grows away from the screen edge. */
  transform: translateX(-18px) scale(var(--scale));
  transform-origin: top left;
  transition: opacity 320ms ease, transform 320ms ease, visibility 0s linear 320ms;
  pointer-events: none;
  /* Children size themselves in em so OverlayFontScale cascades. */
  font-size: calc(15px * var(--font-scale));
  /* Clips the sheen sweep; the specular ::before is inset, so it is safe. */
  overflow: hidden;
}
#card.on {
  opacity: 1; visibility: visible;
  transform: translateX(0) scale(var(--scale));
  transition: opacity 320ms ease, transform 320ms ease, visibility 0s;
}
/* the glass top-light. Lives on a pseudo-element so it never fights the
   transform or the box-shadow. */
#card::before {
  content: ''; position: absolute; inset: 0; border-radius: inherit;
  background: linear-gradient(180deg, var(--specular), transparent 46%);
  pointer-events: none; z-index: 1;
}
#card.success { border-color: var(--success); }
#card.fail    { border-color: var(--danger); }

/* the slow sheen sweep — a separate layer so it can be transform-only.
   #sheenwrap clips it, so the sweep never inflates the card's scroll size. */
#sheenwrap {
  position: absolute; inset: 0; overflow: hidden; border-radius: inherit;
  pointer-events: none; z-index: 6;
}
#sheen {
  position: absolute; top: 0; left: 0; width: 42%; height: 100%;
  background: linear-gradient(100deg, transparent, var(--sheen), transparent);
  transform: translateX(-170%) skewX(-12deg);
  opacity: 0;
}
#card.on #sheen {
  animation: sheenSweep 6s ease-in-out infinite;
}
@keyframes sheenSweep {
  0%        { transform: translateX(-170%) skewX(-12deg); opacity: 0; }
  12%       { opacity: 1; }
  58%, 100% { transform: translateX(360%) skewX(-12deg); opacity: 0; }
}

#banner {
  /* A dreamy glass caption: the flavor ASCII sits in its own translucent
     inset panel with a soft read-glow so it survives bright gameplay. */
  white-space: pre; font-size: 0.88em; line-height: 1.16;
  color: var(--gold); margin-bottom: 9px; min-height: 15px;
  padding: 8px 10px;
  background: rgba(255, 255, 255, 0.05);
  border: 1px solid rgba(255, 255, 255, 0.10);
  border-radius: 12px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#poster {
  white-space: pre; font-size: 1em; line-height: 1.20;
  margin: 0 0 9px; padding: 9px 11px;
  color: var(--text);
  background: rgba(255, 255, 255, 0.05);
  border: 1px solid rgba(255, 255, 255, 0.10);
  border-radius: 12px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#result {
  font-size: 1.16em; font-weight: bold; letter-spacing: 0.6px; margin-bottom: 6px;
  text-shadow: 0 1px 7px var(--read-glow);
}
#card.success #result { color: var(--success); }
#card.fail    #result { color: var(--danger); }

#event {
  font-size: 0.9em; color: var(--accent); margin: -2px 0 6px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#event:empty { display: none; }
/* compact 2x2 grid; the poster owns the middle, the ticker owns the bottom */
#meta {
  font-size: 0.86em; line-height: 1.34; color: var(--text);
  display: grid; grid-template-columns: 1fr 1fr; gap: 2px 16px;
  border-top: 1px solid var(--glass-hairline);
  padding-top: 7px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#meta .pips { letter-spacing: 2px; color: var(--gold); }
#meta .streak { color: var(--gold); }
#ticker {
  margin-top: auto; padding-top: 7px;
  border-top: 1px solid var(--glass-hairline);
  font-size: 0.82em; color: var(--muted);
  white-space: nowrap; overflow: hidden;
  text-shadow: 0 1px 6px var(--read-glow);
}
#ticker b { color: var(--gold); font-weight: normal; }
#debug {
  position: absolute; right: 8px; bottom: 6px; z-index: 70; display: none;
  font-size: 11px; color: var(--muted);
}
body.pos-center #card { left: 50%; transform: translateX(-50%) scale(var(--scale)); transform-origin: top center; }
body.pos-center #card.on { transform: translateX(-50%) scale(var(--scale)); }
body.pos-right  #card { left: auto; right: 40px; transform: translateX(18px) scale(var(--scale)); transform-origin: top right; }
body.pos-right  #card.on { transform: translateX(0) scale(var(--scale)); }
/* the ambient layer tracks whichever anchor the card uses */
body.pos-center #ambient { left: 50%; transform: translateX(-50%); }
body.pos-right  #ambient { left: auto; right: 40px; }

/* Documented kill switch: OverlayAnimationsEnabled = false from settings. */
#app.ambient-off #ambient,
#app.ambient-off #sheenwrap { display: none; }
</style>
</head>
<body class='pos-left'>
<div id='stage'>
  <div id='app'>
    <div id='ambient'>
      <div id='wash'></div>
      <div class='orb o1'></div>
      <div class='orb o2'></div>
      <div class='orb o3'></div>
      <div class='orb o4'></div>
    </div>

    <div id='card'>
      <div id='banner'></div>
      <pre id='poster'></pre>
      <div id='result'></div>
      <div id='meta'></div>
      <div id='ticker'></div>
      <div id='sheenwrap'><div id='sheen'></div></div>
    </div>

    <div id='debug'></div>
  </div>
</div>

<script>
(function () {
  var POLL_MS = 500;
  var params = new URLSearchParams(location.search);
  var position = params.get('position') || 'left';
  if (document.body) document.body.className = 'pos-' + position;
  var debug = params.get('debug') === '1';
  var demo = params.get('demo') === '1';

  var stage = document.getElementById('stage');
  var app = document.getElementById('app');
  var card = document.getElementById('card');
  var elBanner = document.getElementById('banner');
  var elPoster = document.getElementById('poster');
  var elResult = document.getElementById('result');
  var elEvent = document.getElementById('event');
  var elMeta = document.getElementById('meta');
  var elTicker = document.getElementById('ticker');
  var elDebug = document.getElementById('debug');

  var lastEventId = null;
  var lastText = null;
  var tickerIndex = 0;
  var tickerTimer = null;
  var pollTimer = null;

  /* Fixed stage scaled to the source size — any browser source dims just work. */
  function fit() {
    stage.style.transform = 'scale(' + Math.min(window.innerWidth / 1920, window.innerHeight / 1080) + ')';
  }
  window.addEventListener('resize', fit);
  fit();

  /* --- colour -> derived dreamglass tints, injected last (theme layer 3) --- */
  function hexToRgb(hex) {
    var h = (hex || '').replace('#', '');
    if (h.length === 3) h = h[0] + h[0] + h[1] + h[1] + h[2] + h[2];
    var n = parseInt(h, 16);
    if (isNaN(n)) return { r: 233, g: 238, b: 243 };
    return { r: (n >> 16) & 255, g: (n >> 8) & 255, b: n & 255 };
  }
  function rgba(rgb, a) {
    return 'rgba(' + rgb.r + ',' + rgb.g + ',' + rgb.b + ',' + a + ')';
  }
  function mix(a, b, t) {
    return {
      r: Math.round(a.r + (b.r - a.r) * t),
      g: Math.round(a.g + (b.g - a.g) * t),
      b: Math.round(a.b + (b.b - a.b) * t)
    };
  }
  function lighten(rgb, t) { return mix(rgb, { r: 255, g: 255, b: 255 }, t); }

  function applyPalette(st) {
    var text = hexToRgb(st.textColor || '#E9EEF3');
    var panel = hexToRgb(st.panelColor || '#0C1116');
    var border = hexToRgb(st.borderColor || '#2BA61E');
    var success = hexToRgb(st.successColor || '#CCCD25');
    var danger = hexToRgb(st.dangerColor || '#E0503C');
    // accentColor is resolved by the C# from the configured hexes; the border
    // is the documented fallback if a state file predates the field.
    var accent = hexToRgb(st.accentColor || st.borderColor || '#2BA61E');
    var root = document.documentElement.style;
    var successOutcome = st.result === 'success';

    // The outcome colours the whole wash: chartreuse on a getaway, arrest-red
    // on a bust, both blended through the aqua accent so it never floods.
    var tint = successOutcome ? mix(accent, success, 0.42) : mix(accent, danger, 0.42);
    var skyHi = lighten(tint, 0.55);
    var skyLo = mix(tint, panel, 0.45);

    root.setProperty('--text', rgba(text, 1));
    root.setProperty('--panel-hi', rgba(lighten(panel, 0.06), 0.72));
    root.setProperty('--panel-lo', rgba(panel, 0.52));
    root.setProperty('--accent', rgba(accent, 1));
    root.setProperty('--gold', rgba(success, 1));
    root.setProperty('--success', rgba(success, 1));
    root.setProperty('--danger', rgba(danger, 1));
    root.setProperty('--muted', rgba(text, 0.62));
    root.setProperty('--glass-hairline', rgba(lighten(text, 0.10), 0.20));
    root.setProperty('--glass-highlight', rgba(lighten(text, 0.20), 0.30));
    root.setProperty('--read-glow', rgba(panel, 0.85));

    root.setProperty('--wash-a', rgba(skyHi, 0.40));
    root.setProperty('--wash-b', rgba(mix(tint, panel, 0.30), 0.34));
    root.setProperty('--wash-hi', rgba(lighten(tint, 0.30), 0.26));
    root.setProperty('--wash-lo', rgba(mix(panel, accent, 0.20), 0.34));
    root.setProperty('--orb-a', rgba(lighten(tint, 0.35), 0.38));
    root.setProperty('--orb-b', rgba(lighten(accent, 0.55), 0.30));
    root.setProperty('--orb-c', rgba(lighten(tint, 0.65), 0.24));
    root.setProperty('--orb-d', rgba(mix(accent, success, 0.60), 0.26));
    root.setProperty('--card-glow', rgba(accent, 0.12));
    root.setProperty('--sheen', rgba(lighten(text, 0.35), 0.24));
    root.setProperty('--specular', rgba(lighten(text, 0.45), 0.20));

    var scale = parseFloat(st.scale) || 1;
    var font = parseFloat(st.fontScale) || 1;
    root.setProperty('--scale', scale);
    root.setProperty('--font-scale', font);
    /* --scale and --font-scale are consumed in CSS (transform + font-size on
       #card); writing them here as inline styles would fight the slide
       transform and skip the em cascade. */
    app.classList.toggle('ambient-off', st.animations === false);
  }

  function pips(n, max) {
    n = Math.max(0, parseInt(n, 10) || 0);
    // maxStrikes drives the pip count; 3 is only the floor so a 0/maxless state
    // still renders a readable row.
    var total = Math.max(3, parseInt(max, 10) || 0);
    var out = '';
    for (var i = 0; i < n; i++) out += '●';
    for (var j = n; j < total; j++) out += '○';
    return out;
  }

  function addMetaRow(parent, text) {
    var div = document.createElement('div');
    div.textContent = text;
    parent.appendChild(div);
    return div;
  }

  /* Shrink-to-fit safety net: the poster is wrapped to its frame width in C#,
     so this only fires if a hand-edited flavor card or a huge OverlayScale
     would otherwise overflow the card. */
  function fitPoster() {
    var e = elPoster;
    if (!e) return;
    e.style.fontSize = '';
    var cardFont = parseFloat(getComputedStyle(card).fontSize) || 15;
    var size = cardFont;
    while (size > cardFont * 0.6 && e.scrollWidth > e.clientWidth) {
      size -= 1;
      e.style.fontSize = size + 'px';
    }
  }

  function render(st) {
    if (!st || !st.active || Date.now() >= st.expiresAtMs) { hide(); return; }
    applyPalette(st);
    app.classList.add('live');

    if (st.eventId !== lastEventId) {
      lastEventId = st.eventId;
      elBanner.textContent = st.banner || '';
      elPoster.textContent = st.card || '';
      var success = st.result === 'success';
      elResult.textContent = success
        ? (st.crit ? 'CRITICAL SCORE' : 'CLEAN GETAWAY')
        : (st.crit ? 'BUSTED — WORST CASE' : 'BUSTED');
      // A random event, when one fired. textContent only: it is fixed copy.
      elEvent.textContent = st.event || '';

      // Built with textContent/DOM only: usernames and crime strings are chat
      // input, and innerHTML here was an injection sink.
      elMeta.textContent = '';
      addMetaRow(elMeta, (success ? 'AMOUNT  +' : 'FINE    -') + (st.amount || 0));
      addMetaRow(elMeta, 'BALANCE ' + (st.balance || 0));
      addMetaRow(elMeta, 'TIER    ' + (st.tier || ''));

      var strikeRow = document.createElement('div');
      strikeRow.appendChild(document.createTextNode('STRIKES '));
      var pipSpan = document.createElement('span');
      pipSpan.className = 'pips';
      pipSpan.textContent = pips(st.strikes, st.maxStrikes);
      strikeRow.appendChild(pipSpan);
      var threshold = parseInt(st.streakThreshold, 10);
      if (!(threshold > 0)) threshold = 3;
      if ((st.streak || 0) >= threshold) {
        var streakSpan = document.createElement('span');
        streakSpan.className = 'streak';
        streakSpan.textContent = '  HOT STREAK x' + st.streak;
        strikeRow.appendChild(streakSpan);
      }
      elMeta.appendChild(strikeRow);

      fitPoster();
      tickerIndex = 0;
      startTicker(st.mostWanted || []);
    }

    card.className = 'on ' + (st.result === 'success' ? 'success' : 'fail') + (st.crit ? ' crit' : '');
    if (debug) {
      elDebug.style.display = 'block';
      elDebug.textContent = 'event ' + st.eventId + ' · hold ' + st.holdSec + 's';
    }
  }

  function hide() {
    card.className = '';
    app.classList.remove('live');
    lastEventId = null;
    stopTicker();
    // Clear the stale ticker and event so a re-shown card never inherits them.
    elTicker.textContent = '';
    elEvent.textContent = '';
  }

  function startTicker(list) {
    stopTicker();
    elTicker.textContent = '';
    if (!list || !list.length) return;
    var renderTicker = function () {
      if (!list.length) return;
      var w = list[tickerIndex % list.length];
      // textContent/DOM only — a display name is user input.
      elTicker.textContent = 'MOST WANTED   ';
      var b = document.createElement('b');
      b.textContent = w.user || '';
      elTicker.appendChild(b);
      elTicker.appendChild(document.createTextNode('   ' + (w.label || '')));
      tickerIndex++;
    };
    renderTicker();
    tickerTimer = setInterval(renderTicker, 2200);
  }
  function stopTicker() { if (tickerTimer) { clearInterval(tickerTimer); tickerTimer = null; } }

  function poll() {
    var xhr = new XMLHttpRequest();
    xhr.open('GET', 'crime_state.json?t=' + Date.now(), true);
    xhr.onload = function () {
      // CEF reports 0 for a successful local file:// read; Chrome reports 200.
      if (xhr.status !== 200 && xhr.status !== 0) return;
      var st;
      try { st = JSON.parse(xhr.responseText); } catch (e) { return; }
      // Expiry check FIRST: a shown card must hide when its hold elapses even
      // when the state file is byte-identical to the previous poll. Resetting
      // lastText means a later active state with the same bytes still renders.
      if (!st || !st.active || Date.now() >= st.expiresAtMs) {
        lastText = null;
        hide();
        return;
      }
      if (xhr.responseText === lastText) return;
      lastText = xhr.responseText;
      render(st);
      if (debug) elDebug.textContent = 'poll ok · event ' + st.eventId;
    };
    xhr.send();
  }

  /* --- demo reel: success -> bust -> crit --- */
  function pad(s, w) { s = String(s); while (s.length < w) s += ' '; return s.substring(0, w); }
  function center(s, w) {
    s = String(s);
    if (s.length >= w) return s.substring(0, w);
    var left = Math.floor((w - s.length) / 2);
    return new Array(left + 1).join(' ') + s + new Array(w - s.length - left + 1).join(' ');
  }
  function rule(ch, w) { return new Array(w + 1).join(ch); }

  function demoCard(user, crime, tier, width) {
    var out = '+' + rule('=', width) + '+\n';
    out += '|' + center('* * *  WANTED  * * *', width) + '|\n';
    out += '|' + rule('-', width) + '|\n';
    out += '|' + pad('ROBBER   ' + user, width) + '|\n';
    out += '|' + pad('CRIME    ' + crime, width) + '|\n';
    out += '|' + pad('TIER     ' + tier, width) + '|\n';
    out += '|' + rule('-', width) + '|\n';
    out += '+' + rule('=', width) + '+';
    return out;
  }
  function demoBanner(title, sub, width) {
    var out = '+' + rule('=', width) + '+\n';
    out += '|' + pad('  ' + title, width) + '|\n';
    out += '|' + pad('  ' + sub, width) + '|\n';
    out += '+' + rule('=', width) + '+';
    return out;
  }

  function demoReel() {
    var i = 0;
    var W = 56;
    var script = [
      { active: true, eventId: 21, result: 'success', crit: false, amount: 34, balance: 1204, tier: 'Pro',
        strikes: 0, streak: 4, maxStrikes: 3, streakThreshold: 3, holdSec: 8,
        card: demoCard('drewdj4', 'robbed a convenience store', 'Pro', W),
        banner: demoBanner('C L E A N   G E T A W A Y', 'The take is yours.', W) },
      { active: true, eventId: 22, result: 'fail', crit: false, amount: 96, balance: 1108, tier: 'Heist',
        strikes: 2, streak: 0, maxStrikes: 3, streakThreshold: 3, holdSec: 8,
        card: demoCard('drewdj4', 'stealing a police car', 'Heist', W),
        banner: demoBanner('B U S T E D', 'The fine is paid.', W) },
      { active: true, eventId: 23, result: 'success', crit: true, amount: 240, balance: 1348, tier: 'Heist',
        strikes: 2, streak: 1, maxStrikes: 3, streakThreshold: 3, holdSec: 8,
        card: demoCard('drewdj4', 'counterfeiting channel points', 'Heist', W),
        banner: demoBanner('C R I T I C A L !', 'A perfect crime.', W) }
    ];
    var step = function () {
      var st = script[i % script.length];
      st.expiresAtMs = Date.now() + 8000;
      st.mostWanted = [{ user: 'drewdj4', label: '1,348 Points' }, { user: 'chatgremlin', label: '980 Points' }];
      st.scale = 1; st.fontScale = 1; st.animations = true;
      st.textColor = '#E9EEF3'; st.panelColor = '#0C1116'; st.borderColor = '#2BA61E';
      st.successColor = '#CCCD25'; st.dangerColor = '#E0503C';
      st.accentColor = '#98D6E3';
      render(st);
      i++;
    };
    step();                              // first frame fires immediately
    setInterval(step, 9000);
  }

  if (demo) { demoReel(); } else { poll(); pollTimer = setInterval(poll, POLL_MS); }
})();
</script>
</body>
</html>";
    }
}
