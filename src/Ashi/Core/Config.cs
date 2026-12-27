using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ashi.Core;

// 足の設定 (状態ディレクトリの ashi.json)。書くのは人だけで、頭からは触れない。
// 読み込むときに範囲へ丸めるので、ここに無茶な値を書いてもガードレールは外れない (config.ts)。

/// <summary>持ち主の足跡。kind: rss / github / x / forgejo</summary>
public sealed record Feed
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "";
    public string Target { get; set; } = "";
    public string? Title { get; set; }
}

public sealed record BudgetConfig
{
    public double DailyUsd { get; set; }
    public double StepUsd { get; set; }
}

public sealed record SleepConfig
{
    public double MinMinutes { get; set; }
    public double MaxMinutes { get; set; }
}

public sealed record XConfig
{
    public bool Enabled { get; set; }
    public double DailyUsd { get; set; }
    public int MaxPostsPerDay { get; set; }
    public int MaxRepliesPerDay { get; set; }
    public int MentionsEveryMinutes { get; set; }
}

public sealed record StrangerConfig
{
    public bool Enabled { get; set; }
    public string Model { get; set; } = "";
    public int Turns { get; set; }
    /// <summary>この回数に 1 回、自己記述を渡さずに話す (対照)。0 で無し</summary>
    public int BlindEvery { get; set; }
}

public sealed record NewsConfig
{
    public bool Enabled { get; set; }
    public List<string> Feeds { get; set; } = [];
    public double EveryHours { get; set; }
    public double KeepDays { get; set; }
}

/// <summary>観測 (足が同じ URL を数日おきに見に行く) の上限</summary>
public sealed record ObserveConfig
{
    /// <summary>同時に見る問いの数。0 で止める</summary>
    public int Max { get; set; }
    /// <summary>いちばん短い間隔 (日)</summary>
    public int MinDays { get; set; }
    /// <summary>1 本の問いで見に行く回数</summary>
    public int MaxTimes { get; set; }
}

public sealed record FetchConfig
{
    public int MaxBytes { get; set; }
    public int TimeoutMs { get; set; }
}

/// <summary>
/// 設定。項目の順は Bun 版の normalizeConfig が組む順 (ashi.json に書く順) に合わせてある
/// </summary>
public sealed record Config
{
    /// <summary>api / claude-code</summary>
    public string Head { get; set; } = "api";
    public string Model { get; set; } = "";
    public int MaxStepsPerDay { get; set; }
    /// <summary>low / medium / high / xhigh / max</summary>
    public string Effort { get; set; } = "high";
    public BudgetConfig Budget { get; set; } = new();
    public SleepConfig Sleep { get; set; } = new();
    public int ThemeWindow { get; set; }
    public int ThemeWindowMax { get; set; }
    public int MissesToPark { get; set; }
    public int VerifyBatch { get; set; }
    public int MaxOpenPerTheme { get; set; }
    public int ThemeStreakLimit { get; set; }
    public double DetourRate { get; set; }
    public double OwnerShare { get; set; }
    public int ProfileEvery { get; set; }
    public int ReflectEvery { get; set; }
    public List<Feed> Feeds { get; set; } = [];
    public double FeedMinHours { get; set; }
    public XConfig X { get; set; } = new();
    public StrangerConfig Stranger { get; set; } = new();
    public NewsConfig News { get; set; } = new();
    public ObserveConfig Observe { get; set; } = new();
    /// <summary>first / relevant</summary>
    public string OwnerCorrections { get; set; } = "relevant";
    public int SelfBlindEvery { get; set; }
    public int MaxNewQuestions { get; set; }
    public int MaxOpenQuestions { get; set; }
    public int MaxToolRounds { get; set; }
    public bool AllowWeb { get; set; }
    public FetchConfig Fetch { get; set; } = new();

    /// <summary>深い写し (structuredClone)</summary>
    public Config DeepCopy() => ConfigRules.Normalize(Json.Node(this, StateJson.Default.Config));
}

public static partial class ConfigRules
{
    /// <summary>画面で選べるモデル (頭・よそ者)。いまの設定がこれ以外でも、そのまま残す</summary>
    public static readonly string[] Models = ["claude-opus-5-6", "claude-sonnet-5-6", "claude-fable-5-2", "claude-haiku-5-5"];

    public static readonly string[] Efforts = ["low", "medium", "high", "xhigh", "max"];

    public static readonly string[] FeedKinds = ["rss", "github", "forgejo", "x"];

    public static Config Default() => new()
    {
        Head = "api",
        Model = "claude-opus-5-6",
        MaxStepsPerDay = 30,
        Effort = "high",
        Budget = new() { DailyUsd = 2, StepUsd = 0.5 },
        Sleep = new() { MinMinutes = 10, MaxMinutes = 360 },
        ThemeStreakLimit = 3,
        ThemeWindow = 10,
        ThemeWindowMax = 3,
        MissesToPark = 2,
        VerifyBatch = 3,
        MaxOpenPerTheme = 6,
        DetourRate = 0.15,
        OwnerShare = 0.6,
        ProfileEvery = 10,
        ReflectEvery = 5,
        Feeds = [],
        FeedMinHours = 6,
        X = new() { Enabled = false, DailyUsd = 1, MaxPostsPerDay = 3, MaxRepliesPerDay = 10, MentionsEveryMinutes = 60 },
        Stranger = new() { Enabled = true, Model = "claude-sonnet-5-6", Turns = 3 },
        SelfBlindEvery = 5,
        Observe = new() { Max = 3, MinDays = 1, MaxTimes = 5 },
        // 持ち主の判断で、関係する話題のときだけ (2026-09-27)
        OwnerCorrections = "relevant",
        News = new()
        {
            Enabled = true,
            Feeds = ["https://www.nhk.or.jp/rss/news/cat0.xml", "https://news.yahoo.co.jp/rss/topics/top-picks.xml"],
            EveryHours = 12,
            KeepDays = 3,
        },
        MaxNewQuestions = 3,
        MaxOpenQuestions = 50,
        MaxToolRounds = 12,
        AllowWeb = true,
        Fetch = new() { MaxBytes = 200_000, TimeoutMs = 15_000 },
    };

    /// <summary>数なら [min, max] に丸め、そうでなければ fallback</summary>
    private static double Clamp(JsonNode? v, double min, double max, double fallback) =>
        Num(v) is { } n && double.IsFinite(n) ? Math.Min(max, Math.Max(min, n)) : fallback;

    /// <summary>Math.round (0.5 は上へ)</summary>
    public static int Round(double v) => (int)Math.Floor(v + 0.5);

    private static double? Num(JsonNode? v) =>
        // 1e400 のような桁あふれは JS では Infinity (範囲の外なので既定に戻る)。ここでは読めないので null にする
        v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.Number && jv.TryGetValue<double>(out var d) ? d : null;

    private static string? Str(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() == System.Text.Json.JsonValueKind.String ? jv.GetValue<string>() : null;

    private static bool? Bool(JsonNode? v) =>
        v is JsonValue jv && jv.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False
            ? jv.GetValue<bool>()
            : null;

    [GeneratedRegex("^claude-[a-z0-9.-]+$")]
    private static partial Regex ModelName();

    [GeneratedRegex("^https?://")]
    private static partial Regex HttpUrl();

    /// <summary>ashi.json の中身 (一部だけでもよい) を既定で埋め、範囲に丸める (normalizeConfig)</summary>
    public static Config Normalize(JsonNode? raw)
    {
        var r = raw as JsonObject ?? [];
        var d = Default();
        var budget = r["budget"] as JsonObject;
        var sleep = r["sleep"] as JsonObject;
        var fetch = r["fetch"] as JsonObject;
        var x = r["x"] as JsonObject;
        var stranger = r["stranger"] as JsonObject;
        var news = r["news"] as JsonObject;
        var observe = r["observe"] as JsonObject;
        var minMinutes = Clamp(sleep?["minMinutes"], 1, 24 * 60, d.Sleep.MinMinutes);
        var dailyUsd = Clamp(budget?["dailyUsd"], 0, 1000, d.Budget.DailyUsd);
        var model = Str(r["model"]);
        var effort = Str(r["effort"]);
        var strangerModel = Str(stranger?["model"]);
        return new Config
        {
            Head = Str(r["head"]) == "claude-code" ? "claude-code" : "api",
            Model = !string.IsNullOrEmpty(model) ? model : d.Model,
            MaxStepsPerDay = Round(Clamp(r["maxStepsPerDay"], 1, 1000, d.MaxStepsPerDay)),
            Effort = effort is not null && Efforts.Contains(effort) ? effort : d.Effort,
            Budget = new()
            {
                DailyUsd = dailyUsd,
                // 1 歩の上限が 1 日の上限を超えることはない
                StepUsd = Clamp(budget?["stepUsd"], 0, dailyUsd, Math.Min(d.Budget.StepUsd, dailyUsd)),
            },
            Sleep = new()
            {
                MinMinutes = minMinutes,
                MaxMinutes = Clamp(sleep?["maxMinutes"], minMinutes, 7 * 24 * 60, Math.Max(minMinutes, d.Sleep.MaxMinutes)),
            },
            ThemeWindow = Round(Clamp(r["themeWindow"], 1, 100, d.ThemeWindow)),
            ThemeWindowMax = Round(Clamp(r["themeWindowMax"], 1, 100, d.ThemeWindowMax)),
            MissesToPark = Round(Clamp(r["missesToPark"], 1, 100, d.MissesToPark)),
            VerifyBatch = Round(Clamp(r["verifyBatch"], 1, 6, d.VerifyBatch)),
            MaxOpenPerTheme = Round(Clamp(r["maxOpenPerTheme"], 1, 100, d.MaxOpenPerTheme)),
            ThemeStreakLimit = Round(Clamp(r["themeStreakLimit"], 1, 100, d.ThemeStreakLimit)),
            DetourRate = Clamp(r["detourRate"], 0, 1, d.DetourRate),
            OwnerShare = Clamp(r["ownerShare"], 0, 1, d.OwnerShare),
            ProfileEvery = Round(Clamp(r["profileEvery"], 1, 1000, d.ProfileEvery)),
            ReflectEvery = Round(Clamp(r["reflectEvery"], 1, 1000, d.ReflectEvery)),
            Feeds = NormalizeFeeds(r["feeds"]),
            FeedMinHours = Clamp(r["feedMinHours"], 1, 24 * 30, d.FeedMinHours),
            X = new()
            {
                Enabled = Bool(x?["enabled"]) ?? d.X.Enabled,
                DailyUsd = Clamp(x?["dailyUsd"], 0, 100, d.X.DailyUsd),
                MaxPostsPerDay = Round(Clamp(x?["maxPostsPerDay"], 0, 50, d.X.MaxPostsPerDay)),
                MaxRepliesPerDay = Round(Clamp(x?["maxRepliesPerDay"], 0, 100, d.X.MaxRepliesPerDay)),
                MentionsEveryMinutes = Round(Clamp(x?["mentionsEveryMinutes"], 5, 24 * 60, d.X.MentionsEveryMinutes)),
            },
            Stranger = new()
            {
                Enabled = Bool(stranger?["enabled"]) ?? d.Stranger.Enabled,
                Model = strangerModel is not null && ModelName().IsMatch(strangerModel) ? strangerModel : d.Stranger.Model,
                Turns = Round(Clamp(stranger?["turns"], 1, 6, d.Stranger.Turns)),
                BlindEvery = Round(Clamp(stranger?["blindEvery"], 0, 100, d.Stranger.BlindEvery)),
            },
            News = new()
            {
                Enabled = Bool(news?["enabled"]) ?? d.News.Enabled,
                Feeds = news?["feeds"] is JsonArray feeds
                    ? feeds.Select(Str).OfType<string>().Where(s => HttpUrl().IsMatch(s)).Take(10).ToList()
                    : d.News.Feeds,
                EveryHours = Clamp(news?["everyHours"], 1, 24 * 7, d.News.EveryHours),
                KeepDays = Clamp(news?["keepDays"], 1, 30, d.News.KeepDays),
            },
            Observe = new()
            {
                Max = Round(Clamp(observe?["max"], 0, 10, d.Observe.Max)),
                MinDays = Round(Clamp(observe?["minDays"], 1, 30, d.Observe.MinDays)),
                MaxTimes = Round(Clamp(observe?["maxTimes"], 1, 10, d.Observe.MaxTimes)),
            },
            OwnerCorrections = Str(r["ownerCorrections"]) == "first" ? "first" : "relevant",
            SelfBlindEvery = Round(Clamp(r["selfBlindEvery"], 0, 100, d.SelfBlindEvery)),
            MaxNewQuestions = Round(Clamp(r["maxNewQuestions"], 0, 20, d.MaxNewQuestions)),
            MaxOpenQuestions = Round(Clamp(r["maxOpenQuestions"], 1, 1000, d.MaxOpenQuestions)),
            MaxToolRounds = Round(Clamp(r["maxToolRounds"], 0, 50, d.MaxToolRounds)),
            AllowWeb = Bool(r["allowWeb"]) ?? d.AllowWeb,
            Fetch = new()
            {
                MaxBytes = Round(Clamp(fetch?["maxBytes"], 1_000, 5_000_000, d.Fetch.MaxBytes)),
                TimeoutMs = Round(Clamp(fetch?["timeoutMs"], 1_000, 120_000, d.Fetch.TimeoutMs)),
            },
        };
    }

    /// <summary>型付きの設定を丸め直す (保存の前)</summary>
    public static Config Normalize(Config cfg) => Normalize(Json.Node(cfg, StateJson.Default.Config));

    private static List<Feed> NormalizeFeeds(JsonNode? raw)
    {
        if (raw is not JsonArray arr) return [];
        var output = new List<Feed>();
        foreach (var f in arr.OfType<JsonObject>())
        {
            var kind = Str(f["kind"]);
            var target = Str(f["target"]);
            if (kind is null || !FeedKinds.Contains(kind) || string.IsNullOrEmpty(target)) continue;
            var id = Str(f["id"]) is { Length: > 0 } given ? given : $"{kind}:{target}";
            if (output.Any(o => o.Id == id)) continue;
            output.Add(new Feed { Id = id, Kind = kind, Target = target, Title = Str(f["title"]) });
        }
        return output;
    }

    /// <summary>設定の画面のフォーム (applySettingsForm が読む形)</summary>
    public interface IForm
    {
        string? Get(string name);
        IReadOnlyList<string> GetAll(string name);
        bool Has(string name);
    }

    /// <summary>
    /// 設定の画面のフォームを、いまの設定に当てる。フォームに無い項目はそのまま。
    /// チェックボックスは、フォームに載っている印 (…:shown) があるときだけ、無ければオフとして読む。
    /// 範囲は Normalize で丸める (applySettingsForm)
    /// </summary>
    public static Config ApplySettingsForm(Config cfg, IForm f)
    {
        var next = cfg.DeepCopy();
        double? Num(string k)
        {
            var v = f.Get(k);
            if (v is null || v == "") return null;
            return JsNumber(v) is { } n && double.IsFinite(n) ? n : null;
        }
        string? Text(string k) => f.Get(k) is { } v && v.Trim() is { Length: > 0 } t ? t : null;
        bool? Flag(string k) => f.Has($"{k}:shown") ? f.Get(k) == "on" : null;

        if (Text("head") is { } head) next.Head = head == "claude-code" ? "claude-code" : "api";
        if (Text("model") is { } model) next.Model = model;
        if (Text("effort") is { } effort) next.Effort = effort;
        if (Num("maxStepsPerDay") is { } steps) next.MaxStepsPerDay = (int)steps;
        if (Num("maxToolRounds") is { } rounds) next.MaxToolRounds = (int)rounds;
        if (Num("verifyBatch") is { } batch) next.VerifyBatch = (int)batch;
        if (Num("budget.dailyUsd") is { } daily) next.Budget.DailyUsd = daily;
        if (Num("budget.stepUsd") is { } step) next.Budget.StepUsd = step;
        if (Flag("stranger.enabled") is { } se) next.Stranger.Enabled = se;
        if (Text("stranger.model") is { } sm) next.Stranger.Model = sm;
        if (Num("stranger.turns") is { } st) next.Stranger.Turns = (int)st;
        if (Num("stranger.blindEvery") is { } sb) next.Stranger.BlindEvery = (int)sb;
        if (Flag("x.enabled") is { } xe) next.X.Enabled = xe;
        if (Num("x.dailyUsd") is { } xd) next.X.DailyUsd = xd;
        if (Num("x.maxPostsPerDay") is { } xp) next.X.MaxPostsPerDay = (int)xp;
        if (Num("x.maxRepliesPerDay") is { } xr) next.X.MaxRepliesPerDay = (int)xr;
        if (Num("x.mentionsEveryMinutes") is { } xm) next.X.MentionsEveryMinutes = (int)xm;
        // 足跡は行ごと。消す印の付いた行と、行き先が空の行は落とす
        if (f.Has("feeds:shown"))
        {
            List<string> All(string k) => f.GetAll(k).Select(v => (v ?? "").Trim()).ToList();
            var ids = All("feed.id");
            var kinds = All("feed.kind");
            var targets = All("feed.target");
            var titles = All("feed.title");
            var removed = All("feed.remove").ToHashSet();
            next.Feeds = [];
            for (var i = 0; i < ids.Count; i++)
            {
                var target = i < targets.Count ? targets[i] : "";
                var kind = i < kinds.Count ? kinds[i] : "";
                if (target == "" || removed.Contains(i.ToString(System.Globalization.CultureInfo.InvariantCulture)) || !FeedKinds.Contains(kind))
                    continue;
                var title = i < titles.Count ? titles[i] : "";
                next.Feeds.Add(new Feed
                {
                    Id = ids[i] != "" ? ids[i] : $"{kind}-{i + 1}",
                    Kind = kind,
                    Target = target,
                    Title = title != "" ? title : null,
                });
            }
        }
        // 数の項目は丸める前の値 (小数) のまま渡したいので、JsonObject で組み直してから丸める
        var node = Json.Node(next, StateJson.Default.Config)!.AsObject();
        void Raw(string path, double? v)
        {
            if (v is null) return;
            var parts = path.Split('.');
            var o = node;
            for (var i = 0; i < parts.Length - 1; i++) o = o[parts[i]]!.AsObject();
            o[parts[^1]] = v.Value;
        }
        Raw("maxStepsPerDay", Num("maxStepsPerDay"));
        Raw("maxToolRounds", Num("maxToolRounds"));
        Raw("verifyBatch", Num("verifyBatch"));
        Raw("stranger.turns", Num("stranger.turns"));
        Raw("stranger.blindEvery", Num("stranger.blindEvery"));
        Raw("observe.max", Num("observe.max"));
        Raw("observe.minDays", Num("observe.minDays"));
        Raw("observe.maxTimes", Num("observe.maxTimes"));
        Raw("x.maxPostsPerDay", Num("x.maxPostsPerDay"));
        Raw("x.maxRepliesPerDay", Num("x.maxRepliesPerDay"));
        Raw("x.mentionsEveryMinutes", Num("x.mentionsEveryMinutes"));
        return Normalize(node);
    }

    /// <summary>JS の Number(v) に近い読み方 (前後の空白を許し、空は 0)</summary>
    public static double? JsNumber(string v)
    {
        var t = v.Trim();
        if (t == "") return 0;
        if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(t[2..], System.Globalization.NumberStyles.HexNumber, null, out var h) ? h : null;
        return double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? n
            : t switch { "Infinity" or "+Infinity" => double.PositiveInfinity, "-Infinity" => double.NegativeInfinity, _ => null };
    }
}
