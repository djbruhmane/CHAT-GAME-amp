// ============================================================================
//  ROB — Streamer.bot chat game  ·  single action, instant resolution
//  ----------------------------------------------------------------------------
//  Built on the architecture of Hold The Line, which is built on the
//  architecture of aaskjer's Streamer.bot Battleship
//  (https://github.com/aaskjer/Battleship-Game).
//
//  One command (!rob @target) -> one action -> one Execute C# Code sub-action.
//  No ticker, no build phase, no game loop. The whole state machine is one
//  atomic command execution:
//
//      resolve target -> gates -> heat decay -> revenge -> roll -> settle
//      -> two-sided transfer -> shields/pair lock -> cooldown stamp
//      -> overlay event
//
//  This is a TWO-PLAYER economy. A robber steals from a victim, so every
//  economic test asserts the conservation invariant: robber gain === victim
//  loss, the victim never goes below zero, and both balances are exact.
//  Points are never created, destroyed, or moved between platforms.
//
//  COMMAND ID: paste the real !rob command ID over the placeholder below.
//  Recreating the command in Streamer.bot changes its ID and silently stops
//  routing — re-paste it here if that happens.
//
//  External dependencies: NONE. No TawmaeUI, no extension lookups. Points are
//  read/written through the CPH user-var API on the platform-correct store.
//
//  TARGET RESOLUTION (the old game's fatal flaw): the old build resolved a
//  chat-typed name through Tawmae's GetUserInfo, which only ever worked on
//  Twitch. This build resolves with pure CPH API:
//    - Twitch:    CPH.TwitchGetUserInfoByLogin(string) -> TwitchUserInfo
//                 (the only by-name user lookup in Streamer.bot v0.2.4 —
//                  dumped from Streamer.bot.Plugin.Interface.dll with
//                  Mono.Cecil; see TEST_PLAN.md for the evidence)
//    - YouTube /
//      Kick:      no by-name lookup exists (only the bot and broadcaster
//                 accounts). A target resolves only from Streamer.bot's
//                 targetUserId arg, which the command's "Add Target Info"
//                 action fills in. A typed name that cannot be resolved gets
//                 the "I can't see them" reply.
//    - The channel's own bot and broadcaster are never valid victims.
//
//  CROSS-PLATFORM POLICY (locked): a robber may only target users on their own
//  platform. No points ever move between a Twitch balance and a YouTube
//  balance. There is no house funding and no fractional cross-platform loot.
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

public class RobTwist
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

    // --- entry requirements ---
    public long MinRobberBalance { get; set; } = 30;
    public long MinTargetBalance { get; set; } = 20;
    public bool ClampBalanceAtZero { get; set; } = true;

    // --- the steal ---
    public long StealPercentMin { get; set; } = 5;             // percent of the VICTIM's balance
    public long StealPercentMax { get; set; } = 15;
    public long MaxStealCap { get; set; } = 150;
    public long MinSteal { get; set; } = 1;

    // --- the fine ---
    public long FinePercent { get; set; } = 20;                // percent of the ROBBER's own balance
    public long FineMin { get; set; } = 25;
    public long FineMax { get; set; } = 250;
    public double AddictedFineMultiplier { get; set; } = 1.25;

    // --- cooldowns ---
    public int SuccessCooldownMinutes { get; set; } = 30;
    public int FailJailMinutes { get; set; } = 45;

    // --- heat ---
    public int MaxHeat { get; set; } = 5;
    public double HeatPenaltyPerLevel { get; set; } = 5;       // success-rate points lost per heat level
    public double HeatDecayHours { get; set; } = 1;            // one heat level per this many idle hours
    public double MinSuccessRate { get; set; } = 5;            // success-rate floor, percent

    // --- success rate ---
    public double BaseSuccessRate { get; set; } = 30;          // carried over from the old game
    public double AddictedBaseRate { get; set; } = 18;         // flat replacement, NOT a multiplier

    // --- twists: a random side event that bends the take or the fine ---
    // Multiplier scales the take (success) or the fine (fail) before the caps
    // and the balance floor, so every point still moves through the transfer.
    public double TwistChance { get; set; } = 0.25;
    public List<RobTwist> Twists { get; set; } = new List<RobTwist>
    {
        new RobTwist { Name = "Inside man", Outcome = "success", Weight = 3, Multiplier = 1.25, Text = "🕵️ An inside man tipped you off. The take is bigger." },
        new RobTwist { Name = "Guard dog", Outcome = "success", Weight = 3, Multiplier = 0.6, Text = "🐕 A guard dog got a bite in. The take is smaller." },
        new RobTwist { Name = "Open vault", Outcome = "success", Weight = 1, Multiplier = 1.5, Text = "🔓 The vault was already open. Jackpot." },
        new RobTwist { Name = "Bribed guard", Outcome = "fail", Weight = 2, Multiplier = 0.5, Text = "💵 You bribed the night guard. The fine is cut down." },
        new RobTwist { Name = "Undercover cop", Outcome = "fail", Weight = 2, Multiplier = 1.5, Text = "🕶️ An undercover cop was in the crowd. The fine is up." }
    };

    // --- depth ---
    public int VictimShieldMinutes { get; set; } = 60;
    public int PairCooldownMinutes { get; set; } = 120;
    public double RedHotStealMultiplier { get; set; } = 1.5;
    public double RedHotJailMultiplier { get; set; } = 2.0;
    public double CritSuccessChance { get; set; } = 0.05;
    public double CritFailChance { get; set; } = 0.05;
    public double CritStealMultiplier { get; set; } = 2.0;
    public double CritFineMultiplier { get; set; } = 2.0;
    public double CritJailMultiplier { get; set; } = 1.5;
    public double RevengeWindowHours { get; set; } = 24;
    public double RevengeSuccessBonus { get; set; } = 10;

    // --- overlay ---
    public string OverlayFolder { get; set; } = "Overlay";
    public double OverlayScale { get; set; } = 1.0;
    public double OverlayFontScale { get; set; } = 1.0;
    public int OverlayHoldSec { get; set; } = 8;
    public bool OverlayAnimationsEnabled { get; set; } = true;
    // DreamGlass palette. The panel is drawn at 52-72% alpha from in-page
    // gradients (no backdrop blur), so it wants to be a dark neutral rather
    // than a pure black.
    public string OverlayTextColor { get; set; } = "#E9EEF3";
    public string OverlayPanelColor { get; set; } = "#0C1116";
    public string OverlayBorderColor { get; set; } = "#2BA61E";
    public string OverlaySuccessColor { get; set; } = "#CCCD25";
    public string OverlayDangerColor { get; set; } = "#E0503C";
    // The aqua accent. Empty = derived from OverlayBorderColor (lifted toward
    // white, blended toward the text colour, then cooled toward the sky).
    public string OverlayAccentColor { get; set; } = "";

    // --- Streamer.bot native cooldown (UX only; the user var is authoritative) ---
    public bool UseBotCD { get; set; } = true;
    public bool SendActionCD { get; set; } = false;
    public int GlobalCooldown { get; set; } = 0;
    public int UserCooldown { get; set; } = 0;

    // --- logging ---
    public bool LogToFile { get; set; } = true;

    // --- chat templates ---
    // Tokens: {robber} {target} {amount} {robberBal} {targetBal} {heat} {fine}
    //         {time} {points} {redhot} {crit} {revenge} {rate} {bustHeat} {addicted}
    //         {twist}
    // The wording is the old game's; the values all live here now.
    public string MsgSuccess { get; set; } = "💰 HEIST SUCCESS! {robber} lifted {amount} {points} from {target}'s vault. ({robberBal} | {targetBal}){heat}{redhot}{twist}";
    public string MsgFail { get; set; } = "🚔 BUSTED! {robber} tripped the alarm at {target}'s place and paid a {fine} {points} fine. Balance: {robberBal}.{bustHeat}{addicted}{twist}";
    public string MsgCritSuccess { get; set; } = "🔥 CRITICAL HEIST! {robber} cleaned out {target}'s vault — {amount} {points}! ({robberBal} | {targetBal}){heat}{redhot}";
    public string MsgCritFail { get; set; } = "🚨 WORST CASE! {robber} tripped every alarm at {target}'s place and paid {fine} {points}. Balance: {robberBal}.{addicted}";
    public string MsgRevenge { get; set; } = "🗡️ REVENGE! {robber} is settling the score with {target}.";
    public string MsgCooldown { get; set; } = "@{robber}, you need to lay low. Try again in {time}.";
    public string MsgJail { get; set; } = "@{robber}, you're still in the slammer. Try again in {time}.";
    public string MsgShielded { get; set; } = "@{robber}, {target} is still under protection after being robbed. Pick someone else.";
    public string MsgPairCooldown { get; set; } = "@{robber}, you just hit {target} — give it a rest. Try again in {time}.";
    public string MsgSelfRob { get; set; } = "@{robber}, you can't rob yourself. The streets don't work like that.";
    public string MsgDifferentTurf { get; set; } = "@{robber}, they're beyond your reach — different turf.";
    public string MsgUnresolved { get; set; } = "@{robber}, I can't see them — they may need to chat first, or you mistyped the name.";
    public string MsgIneligible { get; set; } = "@{robber}, {target} is off limits. Find someone else.";
    public string MsgNoTarget { get; set; } = "@{robber}, who are you trying to rob? Usage: !rob @username";
    public string MsgMinRobber { get; set; } = "@{robber}, you need at least {amount} {points} to risk a heist!";
    public string MsgMinTarget { get; set; } = "@{robber}, {target} is too broke to rob. Find a richer mark.";
    public string MsgDisabled { get; set; } = "@{robber}, the rob game is closed right now.";
    public string MsgPlatformDisabled { get; set; } = "Rob is not enabled on this platform.";
    public string GlobalCooldownMsg { get; set; } = "Rob is on global cooldown. Try again in {0} seconds.";
    public string UserCooldownMsg { get; set; } = "@{0}, you're on cooldown. Try again in {1} seconds.";

    // --- paths ---
    private static string BaseFolder
    {
        get
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var folder = Path.Combine(baseDir, "Chat Games", "Rob");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    private static string FilePath => Path.Combine(BaseFolder, "ROB-Settings.json");

    public static string LogDirectory => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Chat Games", "Logs");

    public static string ActionLogPath => Path.Combine(LogDirectory, $"ROB-log-{DateTime.Now:yyyy-MM-dd}.txt");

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

    public string GetOverlayHtmlPath() => Path.Combine(GetOverlayDirectory(), "rob_overlay.html");
    public string GetOverlayStatePath() => Path.Combine(GetOverlayDirectory(), "rob_state.json");
    public string GetFlavorPath() => Path.Combine(GetOverlayDirectory(), "flavor.json");
    public string GetLeaderboardPath() => Path.Combine(GetOverlayDirectory(), "leaderboard.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                // Replace, not Append: without this Newtonsoft would merge the
                // file's collections into the inline defaults instead of
                // replacing them. Rob has no list settings today, but the
                // leaderboard is read the same way and the habit is the point.
                var serializerSettings = new JsonSerializerSettings
                {
                    ObjectCreationHandling = ObjectCreationHandling.Replace
                };
                var loaded = JsonConvert.DeserializeObject<Settings>(json, serializerSettings) ?? new Settings();
                if (loaded.MaxHeat < 1) loaded.MaxHeat = 5;
                if (loaded.StealPercentMin < 0) loaded.StealPercentMin = 0;
                if (loaded.StealPercentMax < loaded.StealPercentMin) loaded.StealPercentMax = loaded.StealPercentMin;
                if (loaded.MaxStealCap < 1) loaded.MaxStealCap = 150;
                if (loaded.MinSteal < 0) loaded.MinSteal = 0;
                if (loaded.FineMin < 0) loaded.FineMin = 0;
                if (loaded.FineMax < loaded.FineMin) loaded.FineMax = loaded.FineMin;
                if (loaded.SuccessCooldownMinutes < 0) loaded.SuccessCooldownMinutes = 0;
                if (loaded.FailJailMinutes < 0) loaded.FailJailMinutes = 0;
                if (loaded.VictimShieldMinutes < 0) loaded.VictimShieldMinutes = 0;
                if (loaded.PairCooldownMinutes < 0) loaded.PairCooldownMinutes = 0;
                if (loaded.HeatDecayHours <= 0) loaded.HeatDecayHours = 1;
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
    public string Revenge { get; set; } = "";
}

public class LeaderboardEntry
{
    public string User { get; set; } = "";
    public string Platform { get; set; } = "";
    public string UserId { get; set; } = "";
    public long Earned { get; set; }
    public long Lost { get; set; }
    public long Fined { get; set; }
    public long Heists { get; set; }
    public long Busts { get; set; }
    public long BestTake { get; set; }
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
    public string Robber { get; set; } = "";
    public string Victim { get; set; } = "";
    public string Platform { get; set; } = "";
    public string Result { get; set; } = "";      // "success" | "fail"
    public bool Crit { get; set; }
    public bool Revenge { get; set; }
    public bool RedHot { get; set; }
    public long Amount { get; set; }
    public long Fine { get; set; }
    public long RobberBal { get; set; }
    public long VictimBal { get; set; }
    public long Heat { get; set; }
    public int MaxHeat { get; set; }
    public int JailMinutes { get; set; }
    public int CooldownMinutes { get; set; }
    // maxStrikes-equivalents: the overlay must never hardcode these.
    public int ShieldMinutes { get; set; }
    public int RevengeWindowHours { get; set; }
    public int PairCooldownMinutes { get; set; }
    public int HoldSec { get; set; }
    public long ExpiresAtMs { get; set; }
    public string Card { get; set; } = "";
    public string Banner { get; set; } = "";
    public string Twist { get; set; } = "";
    public double Scale { get; set; } = 1.0;
    public double FontScale { get; set; } = 1.0;
    public bool Animations { get; set; } = true;
    public string TextColor { get; set; } = "#E9EEF3";
    public string PanelColor { get; set; } = "#0C1116";
    public string BorderColor { get; set; } = "#2BA61E";
    public string SuccessColor { get; set; } = "#CCCD25";
    public string DangerColor { get; set; } = "#E0503C";
    public string AccentColor { get; set; } = "";
    public List<WantedEntry> MostWanted { get; set; } = new List<WantedEntry>();
}

// ---------------------------------------------------------------------------
//  Target resolution
// ---------------------------------------------------------------------------

public class ResolvedTarget
{
    public bool Resolved;
    public bool CrossPlatform;
    public string Platform = "";
    public string UserId = "";
    public string UserName = "";
}

// ---------------------------------------------------------------------------
//  The action
// ---------------------------------------------------------------------------

public class CPHInline
{
    // Real !rob command ID (Streamer.bot). Re-paste if the command is recreated.
    private const string RobCommandId = "1f4bfbfb-f4a0-432b-9c25-63c5d846e6e9"; // !rob

    private const string UserNameArg = "userName";
    private const string UserArg = "user";                     // the old game's name arg
    private const string UserIdArg = "userId";
    private const string TargetUserArg = "targetUser";
    private const string TargetUserNameArg = "targetUserName";
    private const string TargetUserIdArg = "targetUserId";
    private const string TargetPlatformArg = "targetPlatform";  // the old game's platform arg
    private const string TargetUserTypeArg = "targetUserType";  // defensive alias
    private const string Input0Arg = "input0";                  // the old game's fallback name arg
    private const string MessageArg = "message";

    private const string TwitchPlatform = "twitch";
    private const string YoutubePlatform = "youtube";
    private const string KickPlatform = "kick";
    private const string DefaultPlatform = "twitch";

    // Per-user persisted vars. Platform is part of the key: Twitch and YouTube
    // economies never mix. All timestamps are UTC ticks (long), never strings.
    private const string CooldownVar = "rob_cooldown";        // long: UTC ticks, "not before" (success)
    private const string JailVar = "rob_jail_until";         // long: UTC ticks, "not before" (bust)
    private const string HeatVar = "rob_heat";                // long
    private const string HeatTsVar = "rob_heat_time";         // long: UTC ticks of the last SUCCESS
    private const string EarnedVar = "rob_earned";            // long: lifetime points stolen
    private const string LostVar = "rob_lost";                // long: lifetime points lost as the victim
    private const string FinedVar = "rob_fined";              // long: lifetime points lost to fines
    private const string HeistsVar = "rob_heists";            // long
    private const string BustsVar = "rob_busts";              // long
    private const string BestTakeVar = "rob_besttake";        // long
    private const string ShieldVar = "rob_shield_until";     // long: victim-side "not before" ticks
    private const string LastRobbedByVar = "rob_last_robbed_by"; // victim-side "platform:uid|ticks"
    private const string PairPrefix = "rob_pair_";            // + sanitized platform:uid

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
        public string Robber = "";
        public string Victim = "";
        public string Platform = "";
        public string Result = "";
        public bool Crit;
        public bool Revenge;
        public bool RedHot;
        public long Amount;
        public long Fine;
        public long RobberBal;
        public long VictimBal;
        public long Heat;
        public int MaxHeat;
        public int JailMinutes;
        public int CooldownMinutes;
        public string Card = "";
        public string Banner = "";
        public string Twist = "";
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
            // first heist would go out with a blank banner.
            EnsureOverlayAsset();
            EnsureFlavorAsset();
            EnsureLeaderboardAsset();
            LoadFlavor();

            // Flip a stale event off. The overlay hides itself on expiresAtMs,
            // but the state file should not keep claiming "active" forever.
            WriteOverlayState();

            // Keep Streamer.bot's native cooldown UX in step with settings. This
            // is a convenience only — the per-user var below is authoritative,
            // because it is what carries the RED HOT doubled jail.
            CPH.CommandSetGlobalCooldownDuration(RobCommandId, _cfg.GlobalCooldown);
            CPH.CommandSetUserCooldownDuration(RobCommandId, _cfg.UserCooldown);

            if (!CPH.TryGetArg("commandId", out string commandId) || string.IsNullOrEmpty(commandId))
                return false;

            string platform = PlatformHelper.DeterminePlatform(this);
            if (!IsPlatformEnabled(platform))
            {
                SendPlatformMessage(platform, _cfg.MsgPlatformDisabled);
                return false;
            }

            CPH.TryGetArg(UserNameArg, out string userName); userName ??= "";
            if (string.IsNullOrWhiteSpace(userName))
            {
                CPH.TryGetArg(UserArg, out userName); userName ??= "";
            }
            CPH.TryGetArg(UserIdArg, out string userId); userId ??= "";
            if (string.IsNullOrWhiteSpace(userName) && string.IsNullOrWhiteSpace(userId))
                return false;

            if (IsBlockedUser(userId, userName, platform)) return true;

            if (!_cfg.Enabled)
            {
                SendPlatformMessage(platform, Fill(_cfg.MsgDisabled, "robber", userName));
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

            if (commandId != RobCommandId) return false;

            return HandleRob(platform, userName, userId);
        }
        catch (Exception ex)
        {
            LogError("Execute error: " + ex.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------------
    //  Target resolution — pure CPH, no Tawmae
    // ---------------------------------------------------------------------

    /// <summary>
    /// Resolves the target to a platform-qualified identity. Streamer.bot's
    /// command args are the only reliable source: a populated targetUserId is
    /// the platform's own id, and targetUserName is display text. A typed name
    /// is resolved only on Twitch (the one by-name lookup in v0.2.4). YouTube
    /// and Kick have no by-name lookup, so a typed name there resolves only
    /// when Streamer.bot supplied the id.
    /// </summary>
    private ResolvedTarget ResolveTarget(string robberPlatform, string message)
    {
        var result = new ResolvedTarget { Platform = robberPlatform };

        // Declared platform (the old game's arg). A different one is a hard
        // cross-platform attempt, decided before any lookup.
        string declared = "";
        CPH.TryGetArg(TargetPlatformArg, out declared); declared ??= "";
        declared = NormalizePlatform(declared);
        if (declared.Length == 0)
        {
            CPH.TryGetArg(TargetUserTypeArg, out declared); declared ??= "";
            declared = NormalizePlatform(declared);
        }
        if (declared.Length > 0 && !string.Equals(declared, robberPlatform, StringComparison.OrdinalIgnoreCase))
        {
            result.CrossPlatform = true;
            result.Platform = declared;
            return result;
        }

        CPH.TryGetArg(TargetUserNameArg, out string targetDisplay); targetDisplay ??= "";
        string name = targetDisplay.Trim().TrimStart('@').Trim();

        // 1. Streamer.bot populated a target id: same platform, trusted id.
        CPH.TryGetArg(TargetUserIdArg, out string targetId); targetId ??= "";
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            result.Resolved = true;
            result.UserId = targetId.Trim();
            result.UserName = name.Length > 0 ? name : result.UserId;
            return result;
        }

        // 2. A typed name from the message (or the old game's arg names).
        if (name.Length == 0)
        {
            CPH.TryGetArg(TargetUserArg, out name); name ??= "";
            name = name.Trim().TrimStart('@').Trim();
        }
        if (name.Length == 0)
        {
            CPH.TryGetArg(Input0Arg, out name); name ??= "";
            name = name.Trim().TrimStart('@').Trim();
        }
        if (name.Length == 0) name = ExtractTargetName(message);
        if (name.Length == 0) return result;            // no target given

        result.UserName = name;

        // 3. By-name lookup. Only Twitch has one. Anywhere else a typed name
        //    cannot be turned into an id, so it is unresolved.
        if (!string.Equals(robberPlatform, TwitchPlatform, StringComparison.OrdinalIgnoreCase))
            return result;

        var info = LookupByName(name);
        if (info != null && !string.IsNullOrWhiteSpace(info.UserId))
        {
            result.Resolved = true;
            result.UserId = info.UserId.Trim();
            result.UserName = string.IsNullOrWhiteSpace(info.UserName) ? name : info.UserName;
        }
        return result;
    }

    private static string NormalizePlatform(string raw)
    {
        var key = (raw ?? "").Trim().ToLowerInvariant();
        switch (key)
        {
            case "twitch": return TwitchPlatform;
            case "youtube": return YoutubePlatform;
            case "kick": return KickPlatform;
            default: return "";
        }
    }

    /// <summary>
    /// Pulls the target name out of the chat message. Streamer.bot hands the
    /// whole message to the code sub-action; the command itself is the first
    /// token, so the next token is the target.
    /// </summary>
    private static string ExtractTargetName(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "";
        var tokens = message.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        int i = 0;
        if (tokens.Length > 0 && tokens[0].StartsWith("!", StringComparison.Ordinal)) i = 1;
        for (; i < tokens.Length; i++)
        {
            var t = tokens[i].Trim().TrimStart('@').TrimEnd(',', '.', '!', '?');
            if (t.Length == 0) continue;
            if (t.StartsWith("!", StringComparison.Ordinal)) continue;
            return t;
        }
        return "";
    }

    // ---------------------------------------------------------------------
    //  The game
    // ---------------------------------------------------------------------

    private bool HandleRob(string platform, string robberName, string robberId)
    {
        try
        {
            DateTime now = DateTime.UtcNow;

            CPH.TryGetArg(MessageArg, out string message); message ??= "";
            var target = ResolveTarget(platform, message);

            if (!target.Resolved)
            {
                if (string.IsNullOrWhiteSpace(target.UserName))
                    SendPlatformMessage(platform, Fill(_cfg.MsgNoTarget, "robber", robberName));
                else
                    SendPlatformMessage(platform, Fill(_cfg.MsgUnresolved, "robber", robberName));
                return false;
            }

            // CROSS-PLATFORM POLICY: no points move, no vars are written.
            if (target.CrossPlatform || !string.Equals(target.Platform, platform, StringComparison.OrdinalIgnoreCase))
            {
                LogInfo("Cross-platform rob refused: " + robberName + " (" + platform + ") -> "
                    + target.UserName + " (" + target.Platform + ")");
                SendPlatformMessage(platform, Fill(_cfg.MsgDifferentTurf, "robber", robberName));
                return false;
            }

            if (string.Equals(target.UserId, robberId, StringComparison.OrdinalIgnoreCase))
            {
                SendPlatformMessage(platform, Fill(_cfg.MsgSelfRob, "robber", robberName));
                return false;
            }

            // The channel's own bot and broadcaster are never valid victims.
            if (IsStreamerAccount(platform, target.UserId))
            {
                SendPlatformMessage(platform, Fill(_cfg.MsgIneligible, "robber", robberName,
                    "target", target.UserName));
                return false;
            }

            long robberBal = GetPoints(platform, robberId);
            long victimBal = GetPoints(platform, target.UserId);

            // --- gate: jail first (a bust outranks a lay-low), then cooldown ---
            long jailTicks = GetUserVar<long>(platform, robberId, JailVar);
            if (jailTicks > 0 && new DateTime(jailTicks, DateTimeKind.Utc) > now)
            {
                double jailLeft = (new DateTime(jailTicks, DateTimeKind.Utc) - now).TotalMinutes;
                SendPlatformMessage(platform, CooldownMessage(robberName, jailLeft, true));
                return false;
            }

            long notBeforeTicks = GetUserVar<long>(platform, robberId, CooldownVar);
            if (notBeforeTicks > 0)
            {
                var notBefore = new DateTime(notBeforeTicks, DateTimeKind.Utc);
                double minsLeft = (notBefore - now).TotalMinutes;
                if (minsLeft > 0)
                {
                    SendPlatformMessage(platform, CooldownMessage(robberName, minsLeft, false));
                    return false;
                }
            }

            if (robberBal < _cfg.MinRobberBalance)
            {
                SendPlatformMessage(platform, Fill(_cfg.MsgMinRobber, "robber", robberName,
                    "amount", FormatNumber(_cfg.MinRobberBalance),
                    "robberBal", FormatNumber(robberBal), "points", _cfg.PointsVarName));
                return false;
            }

            if (victimBal < _cfg.MinTargetBalance)
            {
                SendPlatformMessage(platform, Fill(_cfg.MsgMinTarget, "robber", robberName,
                    "target", target.UserName));
                return false;
            }

            // --- victim shield: consumes nothing, not even a roll ---
            long shieldTicks = GetUserVar<long>(platform, target.UserId, ShieldVar);
            if (shieldTicks > 0 && new DateTime(shieldTicks, DateTimeKind.Utc) > now)
            {
                SendPlatformMessage(platform, Fill(_cfg.MsgShielded, "robber", robberName,
                    "target", target.UserName));
                return false;
            }

            // --- per-pair cooldown: success or failure, the pair is locked ---
            string pairKey = PairPrefix + SanitizeKey(platform + "_" + target.UserId);
            long pairTicks = GetUserVar<long>(platform, robberId, pairKey);
            if (pairTicks > 0 && new DateTime(pairTicks, DateTimeKind.Utc) > now)
            {
                double minsLeft = (new DateTime(pairTicks, DateTimeKind.Utc) - now).TotalMinutes;
                SendPlatformMessage(platform, Fill(_cfg.MsgPairCooldown, "robber", robberName,
                    "target", target.UserName, "time", TimeText(minsLeft)));
                return false;
            }

            // --- heat decay (time, not success) ---
            long heat = GetUserVar<long>(platform, robberId, HeatVar);
            long heatTs = GetUserVar<long>(platform, robberId, HeatTsVar);
            if (heat > 0 && heatTs > 0)
            {
                double idleHours = (now - new DateTime(heatTs, DateTimeKind.Utc)).TotalHours;
                long decay = (long)Math.Floor(idleHours / Math.Max(0.0001, _cfg.HeatDecayHours));
                if (decay > 0) heat = Math.Max(0, heat - decay);
            }
            if (heat > _cfg.MaxHeat) heat = _cfg.MaxHeat;
            bool redHot = heat >= _cfg.MaxHeat && _cfg.MaxHeat > 0;

            // --- revenge: did this victim rob me within the window? ---
            bool revenge = IsRevenge(platform, robberId, target.UserId, target.UserName, now);

            // --- success rate ---
            // Ordering is deliberate and is NOT crime's multiplier semantics:
            //   1. addicted users get a flat replacement base rate (18%)
            //   2. subtract the heat penalty (5 points per heat level)
            //   3. add the revenge bonus (10 points)
            //   4. floor at MinSuccessRate, cap at 100
            bool isAddicted = IsAddictedUser(robberName, platform, robberId);
            double rate = isAddicted ? _cfg.AddictedBaseRate : _cfg.BaseSuccessRate;
            rate -= _cfg.HeatPenaltyPerLevel * heat;
            if (revenge) rate += _cfg.RevengeSuccessBonus;
            if (rate < _cfg.MinSuccessRate) rate = _cfg.MinSuccessRate;
            if (rate > 100) rate = 100;

            int roll = CPH.Between(1, 100);
            bool success = roll <= rate;

            // A random twist can bend the take or the fine. It is rolled once
            // per attempt and only among the twists that match the outcome.
            RobTwist twist = RollTwist(success ? "success" : "fail");

            long amount = 0;
            long fine = 0;
            bool crit = false;
            int cooldownMinutes;
            long newRobberBal = robberBal;
            long newVictimBal = victimBal;

            if (success)
            {
                // Steal 5-15% of the VICTIM's balance.
                long pct = BetweenLong(_cfg.StealPercentMin, _cfg.StealPercentMax);
                amount = (long)Math.Floor(victimBal * (pct / 100.0));

                // RED HOT: +50% take, still under the normal cap.
                if (redHot) amount = (long)Math.Floor(amount * _cfg.RedHotStealMultiplier);

                if (twist != null) amount = (long)Math.Floor(amount * twist.Multiplier);

                crit = RollChance(_cfg.CritSuccessChance);
                if (crit) amount = (long)Math.Floor(amount * _cfg.CritStealMultiplier);

                long cap = crit ? _cfg.MaxStealCap * 2 : _cfg.MaxStealCap;
                if (amount > cap) amount = cap;
                if (amount < _cfg.MinSteal) amount = _cfg.MinSteal;
                // Conservation: never take more than the victim actually has.
                if (amount > victimBal) amount = victimBal;

                newRobberBal = robberBal + amount;
                newVictimBal = victimBal - amount;

                if (!_cfg.FreeGame)
                {
                    SetUserPoints(platform, robberId, newRobberBal);
                    SetUserPoints(platform, target.UserId, newVictimBal);
                }

                // Heat rises on success and the timestamp moves with it.
                heat = Math.Min(_cfg.MaxHeat, heat + 1);

                // Victim-side state: shield + who robbed them last.
                if (!_cfg.FreeGame)
                {
                    SetUserVar(platform, target.UserId, ShieldVar, now.AddMinutes(_cfg.VictimShieldMinutes).Ticks);
                    SetUserVar(platform, target.UserId, LastRobbedByVar,
                        platform + ":" + robberId + "|" + now.Ticks);
                }

                if (!_cfg.FreeGame)
                {
                    SetUserVar(platform, robberId, EarnedVar, GetUserVar<long>(platform, robberId, EarnedVar) + amount);
                    SetUserVar(platform, target.UserId, LostVar, GetUserVar<long>(platform, target.UserId, LostVar) + amount);
                }
                long best = Math.Max(GetUserVar<long>(platform, robberId, BestTakeVar), amount);
                SetUserVar(platform, robberId, HeistsVar, GetUserVar<long>(platform, robberId, HeistsVar) + 1);
                SetUserVar(platform, robberId, BestTakeVar, best);

                cooldownMinutes = _cfg.SuccessCooldownMinutes;

                // The old game's heat tag: " 🔥 Heat 3/5", and at max heat the
                // next-attempt odds. Both are tokens so the wording stays editable.
                string heatTag = heat > 0 ? " 🔥 Heat " + heat + "/" + _cfg.MaxHeat : "";
                string redHotTag = redHot
                    ? " — you're RED HOT, next attempt is " + ((int)Math.Round(rate)) + "%."
                    : "";

                SendPlatformMessage(platform, Fill(crit ? _cfg.MsgCritSuccess : _cfg.MsgSuccess,
                    "robber", robberName, "target", target.UserName, "amount", FormatNumber(amount),
                    "robberBal", FormatNumber(newRobberBal), "targetBal", FormatNumber(newVictimBal),
                    "heat", heatTag, "redhot", redHotTag,
                    "rate", ((int)Math.Round(rate)).ToString(CultureInfo.InvariantCulture),
                    "fine", "0", "points", _cfg.PointsVarName,
                    "crit", crit ? "CRIT" : "", "revenge", revenge ? "REVENGE" : "",
                    "bustHeat", "", "addicted", "",
                    "twist", twist != null ? " " + twist.Text : ""));

                if (revenge)
                {
                    SendPlatformMessage(platform, Fill(_cfg.MsgRevenge,
                        "robber", robberName, "target", target.UserName));
                }
            }
            else
            {
                // Fine 20% of the ROBBER's own balance.
                fine = (long)Math.Floor(robberBal * (_cfg.FinePercent / 100.0));
                if (isAddicted) fine = (long)Math.Floor(fine * _cfg.AddictedFineMultiplier);

                if (twist != null) fine = (long)Math.Floor(fine * twist.Multiplier);

                crit = RollChance(_cfg.CritFailChance);
                if (crit) fine = (long)Math.Floor(fine * _cfg.CritFineMultiplier);

                if (fine > _cfg.FineMax) fine = _cfg.FineMax;
                if (fine < _cfg.FineMin) fine = _cfg.FineMin;
                // The fine is paid out of the robber's balance, so it can never
                // exceed what they actually hold, even when FineMin is larger.
                if (fine > robberBal) fine = robberBal;

                newRobberBal = robberBal - fine;
                if (newRobberBal < 0 && _cfg.ClampBalanceAtZero) newRobberBal = 0;
                if (!_cfg.FreeGame) SetUserPoints(platform, robberId, newRobberBal);

                // Getting caught resets heat to 0 and leaves the timestamp
                // ALONE — the old game reset the timestamp here, which silently
                // decayed heat during the jail sentence. The message still
                // reports the heat that got you pinched.
                long heatBeforeBust = heat;
                heat = 0;

                if (!_cfg.FreeGame)
                {
                    SetUserVar(platform, robberId, FinedVar, GetUserVar<long>(platform, robberId, FinedVar) + fine);
                }
                SetUserVar(platform, robberId, BustsVar, GetUserVar<long>(platform, robberId, BustsVar) + 1);

                cooldownMinutes = _cfg.FailJailMinutes;
                if (redHot) cooldownMinutes = (int)Math.Round(cooldownMinutes * _cfg.RedHotJailMultiplier);
                if (crit) cooldownMinutes = (int)Math.Round(cooldownMinutes * _cfg.CritJailMultiplier);

                string bustHeatTag = heatBeforeBust > 0
                    ? " Your heat (" + heatBeforeBust + ") got you pinched."
                    : "";
                string addictedTag = isAddicted
                    ? " (addict fine +" + Math.Round((_cfg.AddictedFineMultiplier - 1) * 100).ToString(CultureInfo.InvariantCulture) + "%)"
                    : "";

                SendPlatformMessage(platform, Fill(crit ? _cfg.MsgCritFail : _cfg.MsgFail,
                    "robber", robberName, "target", target.UserName, "fine", FormatNumber(fine),
                    "robberBal", FormatNumber(newRobberBal), "amount", "0",
                    "targetBal", FormatNumber(victimBal),
                    "heat", "0", "points", _cfg.PointsVarName,
                    "bustHeat", bustHeatTag, "addicted", addictedTag,
                    "redhot", "", "rate", "", "crit", crit ? "CRIT" : "",
                    "revenge", revenge ? "REVENGE" : "",
                    "twist", twist != null ? " " + twist.Text : ""));
            }

            // --- stamps: exactly one of jail / lay-low is live at a time ---
            SetUserVar(platform, robberId, HeatVar, heat);
            if (success) SetUserVar(platform, robberId, HeatTsVar, now.Ticks);
            if (success)
            {
                SetUserVar(platform, robberId, JailVar, 0L);
                SetUserVar(platform, robberId, CooldownVar, now.AddMinutes(cooldownMinutes).Ticks);
            }
            else
            {
                SetUserVar(platform, robberId, CooldownVar, 0L);
                SetUserVar(platform, robberId, JailVar, now.AddMinutes(cooldownMinutes).Ticks);
            }
            SetUserVar(platform, robberId, pairKey, now.AddMinutes(_cfg.PairCooldownMinutes).Ticks);

            // --- overlay event (leaderboard first, so the ticker is current) ---
            WriteLeaderboard(platform, robberName, robberId);
            WriteLeaderboard(platform, target.UserName, target.UserId);

            RaiseEvent(platform, robberName, target.UserName, success ? "success" : "fail", crit,
                revenge, redHot, amount, fine, newRobberBal, newVictimBal, heat, cooldownMinutes,
                twist != null ? twist.Text : "");

            LogAction(success ? "SUCCESS" : "FAIL", robberName, platform, target.UserName, amount, heat, fine);
            return true;
        }
        catch (Exception ex)
        {
            LogError("HandleRob error: " + ex.Message);
            return false;
        }
    }

    // ---------------------------------------------------------------------
    //  Random picks
    // ---------------------------------------------------------------------

    private bool RollChance(double chance)
    {
        if (chance <= 0) return false;
        if (chance >= 1) return true;
        return CPH.Between(1, 100) <= (int)Math.Round(chance * 100);
    }

    /// <summary>
    /// Rolls the twist chance, then picks a weighted twist among those whose
    /// outcome matches. Returns null when no twist fires this attempt.
    /// </summary>
    private RobTwist RollTwist(string outcome)
    {
        if (!RollChance(_cfg.TwistChance)) return null;

        var pool = (_cfg.Twists ?? new List<RobTwist>())
            .Where(t => t != null && t.Weight > 0
                && string.Equals(t.Outcome, outcome, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (pool.Count == 0) return null;

        long total = 0;
        foreach (var t in pool) total += t.Weight;
        long pick = CPH.Between(0, (int)Math.Min(int.MaxValue, total) - 1);
        long acc = 0;
        foreach (var t in pool)
        {
            acc += t.Weight;
            if (pick < acc) return t;
        }
        return pool[pool.Count - 1];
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
    //  Messaging
    // ---------------------------------------------------------------------

    private string CooldownMessage(string robberName, double minsLeft, bool jail)
    {
        string time = TimeText(minsLeft);
        return Fill(jail ? _cfg.MsgJail : _cfg.MsgCooldown, "robber", robberName, "time", time);
    }

    private static string TimeText(double minsLeft)
    {
        if (minsLeft < 1.5)
        {
            int secs = Math.Max(1, (int)Math.Ceiling(minsLeft * 60));
            return secs + (secs == 1 ? " second" : " seconds");
        }
        int mins = (int)Math.Ceiling(minsLeft);
        return mins + (mins == 1 ? " minute" : " minutes");
    }

    // ---------------------------------------------------------------------
    //  Revenge + heat helpers
    // ---------------------------------------------------------------------

    private bool IsRevenge(string platform, string robberId, string victimId, string victimName, DateTime now)
    {
        try
        {
            string raw = GetUserVar<string>(platform, victimId, LastRobbedByVar);
            if (string.IsNullOrEmpty(raw)) return false;

            int bar = raw.IndexOf('|');
            if (bar <= 0) return false;

            string who = raw.Substring(0, bar);
            string ticksRaw = raw.Substring(bar + 1);
            if (!long.TryParse(ticksRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long ticks))
                return false;

            if (!string.Equals(who, IdentityKey(platform, robberId), StringComparison.Ordinal)) return false;

            double hours = (now - new DateTime(ticks, DateTimeKind.Utc)).TotalHours;
            return hours >= 0 && hours <= _cfg.RevengeWindowHours;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>platform:uid as a stable string key.</summary>
    private static string IdentityKey(string platform, string uid) => platform + ":" + uid;

    private static string SanitizeKey(string raw)
    {
        var sb = new StringBuilder();
        foreach (char c in raw)
            sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }

    // ---------------------------------------------------------------------
    //  Overlay event + state
    // ---------------------------------------------------------------------

    private void RaiseEvent(string platform, string robber, string victim, string result, bool crit,
        bool revenge, bool redHot, long amount, long fine, long robberBal, long victimBal,
        long heat, int cooldownMinutes, string twistText)
    {
        try
        {
            var now = DateTime.UtcNow;
            bool success = result == "success";
            _pending = new PendingEvent
            {
                Id = now.Ticks,
                Robber = robber,
                Victim = victim,
                Platform = platform,
                Result = result,
                Crit = crit,
                Revenge = revenge,
                RedHot = redHot,
                Amount = amount,
                Fine = fine,
                RobberBal = robberBal,
                VictimBal = victimBal,
                Heat = heat,
                MaxHeat = _cfg.MaxHeat,
                JailMinutes = success ? 0 : cooldownMinutes,
                CooldownMinutes = success ? cooldownMinutes : 0,
                Card = BuildVaultPoster(robber, victim, success, amount, fine, heat, _cfg.MaxHeat),
                Banner = SelectBanner(result, crit, revenge),
                Twist = twistText ?? ""
            };
            _pendingExpires = now.AddSeconds(Math.Max(1, _cfg.OverlayHoldSec));
            WriteOverlayState();
        }
        catch (Exception ex)
        {
            LogError("RaiseEvent error: " + ex.Message);
        }
    }

    private string SelectBanner(string result, bool crit, bool revenge)
    {
        if (_flavor == null) return "";
        if (revenge && !string.IsNullOrEmpty(_flavor.Revenge)) return _flavor.Revenge;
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
                Robber = active ? _pending.Robber : "",
                Victim = active ? _pending.Victim : "",
                Platform = active ? _pending.Platform : "",
                Result = active ? _pending.Result : "",
                Crit = active && _pending.Crit,
                Revenge = active && _pending.Revenge,
                RedHot = active && _pending.RedHot,
                Amount = active ? _pending.Amount : 0,
                Fine = active ? _pending.Fine : 0,
                RobberBal = active ? _pending.RobberBal : 0,
                VictimBal = active ? _pending.VictimBal : 0,
                Heat = active ? _pending.Heat : 0,
                MaxHeat = active ? _pending.MaxHeat : _cfg.MaxHeat,
                JailMinutes = active ? _pending.JailMinutes : 0,
                CooldownMinutes = active ? _pending.CooldownMinutes : 0,
                ShieldMinutes = _cfg.VictimShieldMinutes,
                RevengeWindowHours = (int)Math.Round(_cfg.RevengeWindowHours),
                PairCooldownMinutes = _cfg.PairCooldownMinutes,
                HoldSec = _cfg.OverlayHoldSec,
                ExpiresAtMs = active ? new DateTimeOffset(_pendingExpires).ToUnixTimeMilliseconds() : 0,
                Card = active ? _pending.Card : "",
                Banner = active ? _pending.Banner : "",
                Twist = active ? _pending.Twist : "",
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
            var entries = JsonConvert.DeserializeObject<List<LeaderboardEntry>>(File.ReadAllText(path),
                new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })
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
    //  ASCII vault poster
    // ---------------------------------------------------------------------

    private static string BuildVaultPoster(string robber, string victim, bool success,
        long amount, long fine, long heat, int maxHeat)
    {
        const int width = 34;
        var sb = new StringBuilder();
        sb.AppendLine("+" + new string('=', width) + "+");
        sb.AppendLine("|" + PadCenter("H E I S T   R E P O R T", width) + "|");
        sb.AppendLine("+" + new string('=', width) + "+");
        foreach (var line in Wrap("ROBBER  " + robber, width)) sb.AppendLine("|" + PadRight(line, width) + "|");
        foreach (var line in Wrap("VICTIM  " + victim, width)) sb.AppendLine("|" + PadRight(line, width) + "|");
        string take = success ? "TAKE    +" + amount : "FINE    -" + fine;
        foreach (var line in Wrap(take, width)) sb.AppendLine("|" + PadRight(line, width) + "|");
        sb.AppendLine("|" + PadRight("HEAT    " + HeatPips(heat, maxHeat), width) + "|");
        sb.AppendLine("+" + new string('=', width) + "+");
        return sb.ToString().TrimEnd();
    }

    internal static string HeatPips(long heat, int maxHeat)
    {
        long n = Math.Max(0, heat);
        int total = Math.Max(1, maxHeat);
        var sb = new StringBuilder();
        for (long i = 0; i < n; i++) sb.Append('●');
        for (long i = n; i < total; i++) sb.Append('○');
        return sb.ToString();
    }

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var words = (text ?? "").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        var cur = new StringBuilder();
        foreach (var w in words)
        {
            if (cur.Length == 0) { cur.Append(w); continue; }
            if (cur.Length + 1 + w.Length <= width) { cur.Append(' ').Append(w); }
            else { lines.Add(cur.ToString()); cur.Clear(); cur.Append(w); }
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
            try
            {
                entries = JsonConvert.DeserializeObject<List<LeaderboardEntry>>(File.ReadAllText(path),
                    new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace })
                          ?? new List<LeaderboardEntry>();
            }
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
                    Lost = GetUserVar<long>(platform, userId, LostVar),
                    Fined = GetUserVar<long>(platform, userId, FinedVar),
                    Heists = GetUserVar<long>(platform, userId, HeistsVar),
                    Busts = GetUserVar<long>(platform, userId, BustsVar),
                    BestTake = GetUserVar<long>(platform, userId, BestTakeVar)
                });
            }
            else
            {
                existing.User = user;
                existing.Earned = GetUserVar<long>(platform, userId, EarnedVar);
                existing.Lost = GetUserVar<long>(platform, userId, LostVar);
                existing.Fined = GetUserVar<long>(platform, userId, FinedVar);
                existing.Heists = GetUserVar<long>(platform, userId, HeistsVar);
                existing.Busts = GetUserVar<long>(platform, userId, BustsVar);
                existing.BestTake = GetUserVar<long>(platform, userId, BestTakeVar);
            }

            entries = entries.OrderByDescending(e => e.Earned)
                .ThenByDescending(e => e.BestTake)
                .ThenByDescending(e => e.Heists)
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

    private const int OverlayAssetVersion = 3;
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
        var match = System.Text.RegularExpressions.Regex.Match(html ?? "", @"rob-overlay-version:\s*(\d+)");
        return match.Success && int.TryParse(match.Groups[1].Value, out int version) ? version : 0;
    }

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
                    var existing = JsonConvert.DeserializeObject<FlavorData>(File.ReadAllText(path),
                        new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace });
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
                ? JsonConvert.DeserializeObject<FlavorData>(File.ReadAllText(path),
                    new JsonSerializerSettings { ObjectCreationHandling = ObjectCreationHandling.Replace }) ?? new FlavorData()
                : new FlavorData();
        }
        catch (Exception ex)
        {
            LogError("LoadFlavor error: " + ex.Message);
            _flavor = new FlavorData();
        }
    }

    private static string DefaultTitle() => "R O B";

    private static string DefaultFlavorJson()
    {
        var flavor = new FlavorData
        {
            Title = DefaultTitle(),
            Wanted = "+==================================+\n|        H E I S T   R E P O R T   |\n+==================================+",
            Success = "+==================================+\n|        CLEAN GETAWAY              |\n|   The take is yours.             |\n+==================================+",
            Fail = "+==================================+\n|        BUSTED                     |\n|   The fine is paid.              |\n+==================================+",
            CritSuccess = "+==================================+\n|        CRITICAL!                  |\n|   A perfect heist.               |\n+==================================+",
            CritFail = "+==================================+\n|        WORST CASE                 |\n|   The law was waiting.           |\n+==================================+",
            Revenge = "+==================================+\n|        REVENGE                    |\n|   The score is settled.          |\n+==================================+"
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
            // userType is Streamer.bot's own platform variable ("twitch" or
            // "youtube" — see the RhymeTime action's variable list), so it is
            // checked alongside the source keys. An unrecognized value (Twitch
            // also uses userType for admin/mod/sub) falls through instead of
            // stopping the search.
            string[] keys = { "commandSource", "eventSource", "__source", "source", "userType" };
            foreach (var key in keys)
            {
                if (self.CPH.TryGetArg(key, out string raw) && !string.IsNullOrEmpty(raw))
                {
                    if (_rawToPlatform.TryGetValue(raw, out var plat)) return plat;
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

    /// <summary>
    /// The only by-name user lookup in Streamer.bot v0.2.4. Dumped from
    /// Streamer.bot.Plugin.Interface.dll with Mono.Cecil:
    ///   IInlineInvokeProxy :: TwitchUserInfo TwitchGetUserInfoByLogin(string userLogin)
    ///   TwitchUserInfo : BaseUserInfo { UserName, UserLogin, UserId, ... }
    /// YouTube and Kick have no by-name lookup. They expose only their bot and
    /// broadcaster accounts (YouTubeGetBot, YouTubeGetBroadcaster, KickGetBot,
    /// KickGetBroadcaster), so a typed YouTube or Kick name cannot be resolved.
    /// </summary>
    private Streamer.bot.Plugin.Interface.Model.TwitchUserInfo LookupByName(string name)
    {
        try
        {
            return CPH.TwitchGetUserInfoByLogin(name);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// True when the id is the channel's own Twitch bot or broadcaster. Those
    /// accounts are never valid victims. Only Twitch is checked: the YouTube
    /// and Kick bot/broadcaster types are not verified against the installed
    /// API, and an unverified member access would stop the action compiling.
    /// A failed lookup is treated as "not one of them".
    /// </summary>
    private bool IsStreamerAccount(string platform, string uid)
    {
        if (string.IsNullOrEmpty(uid)) return false;
        if (!string.Equals(platform, TwitchPlatform, StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            return SameId(CPH.TwitchGetBot()?.UserId, uid)
                || SameId(CPH.TwitchGetBroadcaster()?.UserId, uid);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SameId(string a, string b)
    {
        return !string.IsNullOrEmpty(a) && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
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

    internal void LogInfo(string message) { try { CPH.LogInfo("[ROB] " + message); } catch (Exception) { } }
    internal void LogError(string message) { try { CPH.LogError("[ROB] " + message); } catch (Exception) { } }

    internal void LogAction(string result, string robber, string platform, string victim,
        long amount, long heat, long fine)
    {
        LogInfo(result + " " + robber + " (" + platform + ") -> " + victim + " amount=" + amount
            + " heat=" + heat + " fine=" + fine);

        if (_cfg != null && !_cfg.LogToFile) return;

        try
        {
            string dir = Settings.LogDirectory;
            Directory.CreateDirectory(dir);
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                + " | " + result + " | " + platform + " | " + robber + " -> " + victim
                + " | amount=" + amount + " | heat=" + heat + " | fine=" + fine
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
<!-- rob-overlay-version: 3 -->
<!--
  ============================================================================
  ROB — OBS overlay  ·  DREAMGLASS theme (Frutiger Aero)
  ----------------------------------------------------------------------------
  What it is   Event overlay for the Streamer.bot chat game ""Rob"". Polls
               rob_state.json (500 ms) from the same folder. Fully
               transparent and inert while no heist is on screen; a dreamy
               glass vault poster slides in when a rob resolves and vanishes
               after the configured hold.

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
                 Local file = C:\Streamer.bot\Chat Games\Rob\Overlay\rob_overlay.html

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

  Version marker rob-overlay-version: 3   (bump + OverlayAssetVersion on the C# side)
  ============================================================================
-->
<!-- Rob — built on the architecture of aaskjer's Streamer.bot Battleship (https://github.com/aaskjer/Battleship-Game) -->
<html lang='en'>
<head>
<meta charset='UTF-8' />
<title>Rob</title>
<style>
/* === DREAMGLASS THEME ===
   Frutiger Aero glass: aqua light, cloud haze, bokeh orbs, specular top-light
   and a slow sheen sweep. The identity accents stay the channel's:
     Text      #E9EEF3  primary copy
     Border    #2BA61E  channel green — rules, pips, accent border
     Success   #CCCD25  chartreuse — heist, RED HOT, clean getaway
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
   (the palette would never follow ROB-Settings.json). Plain declarations let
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
  --sheen: rgba(233, 238, 243, 0.24);
  --specular: rgba(233, 238, 243, 0.20);
  --card-glow: rgba(152, 214, 227, 0.12);
  --stage-bg: transparent;
}

html, body {
  margin: 0; padding: 0; background: transparent; overflow: hidden;
  font-family: 'Cascadia Mono', 'JetBrains Mono', 'Courier New', Courier, monospace;
  color: var(--text);
}
#app { position: absolute; inset: 0; }

/* --- ambient: sky wash + drifting bokeh orbs, anchored behind the card --- */
#ambient {
  position: absolute; left: 40px; top: 40px; z-index: 1;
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
  position: absolute; left: 40px; top: 40px; z-index: 40;
  min-width: 380px; max-width: 560px;
  box-sizing: border-box;
  padding: 16px 20px 14px;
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
  font-size: calc(14px * var(--font-scale));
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
  white-space: pre; font-size: 0.86em; line-height: 1.15;
  color: var(--gold); margin-bottom: 10px; min-height: 15px;
  padding: 8px 10px;
  background: rgba(255, 255, 255, 0.05);
  border: 1px solid rgba(255, 255, 255, 0.10);
  border-radius: 12px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#poster {
  white-space: pre; font-size: 0.95em; line-height: 1.18;
  margin: 0 0 12px; padding: 10px 12px;
  color: var(--text);
  background: rgba(255, 255, 255, 0.05);
  border: 1px solid rgba(255, 255, 255, 0.10);
  border-radius: 12px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#result {
  font-size: 1.21em; font-weight: bold; letter-spacing: 0.6px; margin-bottom: 6px;
  text-shadow: 0 1px 7px var(--read-glow);
}
#card.success #result { color: var(--success); }
#card.fail    #result { color: var(--danger); }

/* --- RED HOT / REVENGE badges --- */
#twist {
  font-size: 0.9em; color: var(--accent); margin: -2px 0 6px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#twist:empty { display: none; }
#badges { margin-bottom: 8px; }
.badge {
  display: inline-block; margin: 0 6px 4px 0; padding: 2px 8px;
  font-size: 0.82em; letter-spacing: 1px; border-radius: 6px;
  border: 1px solid var(--glass-hairline);
}
.badge.redhot { color: var(--gold); border-color: var(--gold); }
.badge.revenge { color: var(--accent); border-color: var(--accent); }

#meta {
  /* pre-wrap keeps the space-padded labels aligned; the rows are built as
     separate divs so nothing dynamic is ever parsed as markup. */
  white-space: pre-wrap;
  font-size: 0.93em; line-height: 1.5; color: var(--text);
  border-top: 1px solid var(--glass-hairline);
  padding-top: 9px;
  text-shadow: 0 1px 6px var(--read-glow);
}
#meta .pips { letter-spacing: 2px; color: var(--gold); }
#meta .redhot { color: var(--gold); }
#ticker {
  margin-top: 10px; padding-top: 8px;
  border-top: 1px solid var(--glass-hairline);
  font-size: 0.86em; color: var(--muted);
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
    <div id='twist'></div>
    <div id='badges'></div>
    <div id='meta'></div>
    <div id='ticker'></div>
    <div id='sheenwrap'><div id='sheen'></div></div>
  </div>

  <div id='debug'></div>
</div>

<script>
(function () {
  var POLL_MS = 500;
  var params = new URLSearchParams(location.search);
  var position = params.get('position') || 'left';
  if (document.body) document.body.className = 'pos-' + position;
  var debug = params.get('debug') === '1';
  var demo = params.get('demo') === '1';

  var app = document.getElementById('app');
  var card = document.getElementById('card');
  var elBanner = document.getElementById('banner');
  var elPoster = document.getElementById('poster');
  var elResult = document.getElementById('result');
  var elTwist = document.getElementById('twist');
  var elBadges = document.getElementById('badges');
  var elMeta = document.getElementById('meta');
  var elTicker = document.getElementById('ticker');
  var elDebug = document.getElementById('debug');

  var lastEventId = null;
  var lastText = null;
  var tickerIndex = 0;
  var tickerTimer = null;
  var pollTimer = null;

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
    // maxHeat drives the pip count; 1 is only the floor so a 0/maxless state
    // still renders a readable row.
    var total = Math.max(1, parseInt(max, 10) || 0);
    var out = '';
    for (var i = 0; i < n; i++) out += '●';
    for (var j = n; j < total; j++) out += '○';
    return out;
  }

  function addMetaRow(parent, text, className) {
    var div = document.createElement('div');
    if (className) div.className = className;
    div.textContent = text;
    parent.appendChild(div);
    return div;
  }

  function addBadge(parent, text, className) {
    var span = document.createElement('span');
    span.className = 'badge ' + className;
    span.textContent = text;
    parent.appendChild(span);
  }

  /* Shrink-to-fit safety net: the poster is wrapped to its frame width in C#,
     so this only fires if a hand-edited flavor card or a huge OverlayScale
     would otherwise overflow the card. */
  function fitPoster() {
    var e = elPoster;
    if (!e) return;
    e.style.fontSize = '';
    var cardFont = parseFloat(getComputedStyle(card).fontSize) || 14;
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
      // A random twist, when one fired. textContent only: it is fixed copy.
      elTwist.textContent = st.twist || '';

      // Badges are built with DOM only: every string here is either a fixed
      // literal or a number from the state file.
      elBadges.textContent = '';
      if (st.redHot) addBadge(elBadges, 'RED HOT', 'redhot');
      if (st.revenge) addBadge(elBadges, 'REVENGE', 'revenge');

      // Built with textContent/DOM only: usernames are chat input, and
      // innerHTML here was an injection sink.
      elMeta.textContent = '';
      addMetaRow(elMeta, (success ? 'TAKE    +' : 'FINE    -') + (success ? st.amount : st.fine));
      addMetaRow(elMeta, 'ROBBER  ' + (st.robberBal || 0));
      addMetaRow(elMeta, 'VICTIM  ' + (st.victimBal || 0));

      var heatRow = document.createElement('div');
      heatRow.appendChild(document.createTextNode('HEAT    '));
      var pipSpan = document.createElement('span');
      pipSpan.className = 'pips';
      pipSpan.textContent = pips(st.heat, st.maxHeat);
      heatRow.appendChild(pipSpan);
      if (st.redHot) {
        var hotSpan = document.createElement('span');
        hotSpan.className = 'redhot';
        hotSpan.textContent = '  RED HOT';
        heatRow.appendChild(hotSpan);
      }
      elMeta.appendChild(heatRow);

      var timing = success
        ? 'LAY LOW ' + (st.cooldownMinutes || 0) + ' MIN'
        : 'SLAMMER ' + (st.jailMinutes || 0) + ' MIN';
      addMetaRow(elMeta, timing);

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
    // Clear the stale ticker and twist so a re-shown card never inherits them.
    elTicker.textContent = '';
    elTwist.textContent = '';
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
    xhr.open('GET', 'rob_state.json?t=' + Date.now(), true);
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

  function demoCard(robber, victim, success, amount, fine, heat, maxHeat) {
    var line = '+==================================+';
    var out = line + '\n';
    out += '|' + center('H E I S T   R E P O R T', 34) + '|\n';
    out += line + '\n';
    out += '|' + pad('ROBBER  ' + robber, 34) + '|\n';
    out += '|' + pad('VICTIM  ' + victim, 34) + '|\n';
    out += '|' + pad(success ? 'TAKE    +' + amount : 'FINE    -' + fine, 34) + '|\n';
    out += '|' + pad('HEAT    ' + pips(heat, maxHeat), 34) + '|\n';
    out += line;
    return out;
  }
  function pad(s, w) { s = String(s); while (s.length < w) s += ' '; return s.substring(0, w); }
  function center(s, w) {
    s = String(s);
    if (s.length >= w) return s.substring(0, w);
    var left = Math.floor((w - s.length) / 2);
    return new Array(left + 1).join(' ') + s + new Array(w - s.length - left + 1).join(' ');
  }

  function demoReel() {
    var i = 0;
    var script = [
      { active: true, eventId: 11, result: 'success', crit: false, revenge: false, redHot: false,
        amount: 42, fine: 0, robberBal: 1204, victimBal: 78, heat: 2, maxHeat: 5,
        jailMinutes: 0, cooldownMinutes: 30,
        banner: '+==================================+\n|        CLEAN GETAWAY              |\n|   The take is yours.             |\n+==================================+',
        card: demoCard('drewdj4', 'chatgremlin', true, 42, 0, 2, 5) },
      { active: true, eventId: 12, result: 'fail', crit: false, revenge: false, redHot: false,
        amount: 0, fine: 240, robberBal: 964, victimBal: 120, heat: 0, maxHeat: 5,
        jailMinutes: 45, cooldownMinutes: 0,
        banner: '+==================================+\n|        BUSTED                     |\n|   The fine is paid.              |\n+==================================+',
        card: demoCard('drewdj4', 'chatgremlin', false, 0, 240, 0, 5) },
      { active: true, eventId: 13, result: 'success', crit: true, revenge: true, redHot: true,
        amount: 300, fine: 0, robberBal: 1264, victimBal: 0, heat: 5, maxHeat: 5,
        jailMinutes: 0, cooldownMinutes: 30,
        banner: '+==================================+\n|        REVENGE                    |\n|   The score is settled.          |\n+==================================+',
        card: demoCard('chatgremlin', 'drewdj4', true, 300, 0, 5, 5) }
    ];
    var step = function () {
      var st = script[i % script.length];
      st.expiresAtMs = Date.now() + 8000;
      st.mostWanted = [{ user: 'drewdj4', label: '1,264 Points' }, { user: 'chatgremlin', label: '980 Points' }];
      st.holdSec = 8; st.scale = 1; st.fontScale = 1; st.animations = true;
      st.shieldMinutes = 60; st.revengeWindowHours = 24; st.pairCooldownMinutes = 120;
      st.textColor = '#E9EEF3'; st.panelColor = '#0C1116'; st.borderColor = '#2BA61E';
      st.successColor = '#CCCD25'; st.dangerColor = '#E0503C';
      st.accentColor = '#98D5E5';
      render(st);
      i++;
    };
    step();
    setInterval(step, 9000);
  }

  if (demo) { demoReel(); } else { poll(); pollTimer = setInterval(poll, POLL_MS); }
})();
</script>
</body>
</html>
";
    }

}

