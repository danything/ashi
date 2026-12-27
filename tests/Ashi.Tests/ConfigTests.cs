using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Tests;

[TestClass]
public sealed class ConfigTests
{
    private sealed class Form(JsonArray pairs) : ConfigRules.IForm
    {
        private IEnumerable<(string K, string V)> All() =>
            pairs.Select(p => (p![0]!.GetValue<string>(), p[1]!.GetValue<string>()));

        public string? Get(string name) => All().Where(p => p.K == name).Select(p => p.V).FirstOrDefault();
        public IReadOnlyList<string> GetAll(string name) => All().Where(p => p.K == name).Select(p => p.V).ToList();
        public bool Has(string name) => All().Any(p => p.K == name);
    }

    [TestMethod(DisplayName = "normalizeConfig は Bun 版と同じ値に丸める")]
    public void NormalizeMatchesBun()
    {
        var i = 0;
        foreach (var c in Golden.Read("core/normalize.json").AsArray())
        {
            var actual = Json.Node(ConfigRules.Normalize(c!["input"]?.DeepClone()), StateJson.Default.Config);
            Golden.AssertSame(c["output"], actual, $"#{i++} {c["input"]?.ToJsonString()}");
        }
    }

    [TestMethod(DisplayName = "設定の画面のフォームを Bun 版と同じに当てる")]
    public void SettingsFormMatchesBun()
    {
        var i = 0;
        foreach (var c in Golden.Read("core/settings-form.json").AsArray())
        {
            var actual = ConfigRules.ApplySettingsForm(ConfigRules.Default(), new Form(c!["pairs"]!.AsArray()));
            Golden.AssertSame(c["output"], Json.Node(actual, StateJson.Default.Config), $"#{i++}");
        }
    }

    [TestMethod(DisplayName = "モデルを替えて保存したら、いつ何から何に替えたかがログに残る(替えなければ書かない)")]
    public void ModelChangeIsLogged()
    {
        var store = Helpers.FreshStore();
        var old = store.Config();
        old.Model = "claude-opus-5-5";
        old.Stranger.Model = "claude-sonnet-5-5";
        store.SaveConfig(old);
        // 前のモデルのままの設定は、書き換えずに読める
        Assert.AreEqual("claude-opus-5-5", store.Config().Model);
        var runtime = new Runtime(store);
        var next = store.Config();
        next.Model = "claude-opus-5-6";
        runtime.SaveConfig(next, "持ち主");
        next.Stranger.Model = "claude-sonnet-5-6";
        runtime.SaveConfig(next, "持ち主");
        var logs = store.RecentLog(10).Where(l => l.Event == "settings").Select(l => l.Raw).ToList();
        Assert.HasCount(2, logs);
        var first = logs.Single(l => l["model"] is not null);
        Assert.AreEqual("""{"from":"claude-opus-5-5","to":"claude-opus-5-6"}""", first["model"]!.ToJsonString());
        Assert.IsNull(first["strangerModel"]);
        var second = logs.Single(l => l["strangerModel"] is not null);
        Assert.AreEqual("""{"from":"claude-sonnet-5-5","to":"claude-sonnet-5-6"}""", second["strangerModel"]!.ToJsonString());
        Assert.IsNull(second["model"]);
    }

    [TestMethod(DisplayName = "桁あふれの数は既定に戻す (JS では Infinity で範囲の外)")]
    public void Overflow() => Assert.AreEqual(30, ConfigRules.Normalize(JsonNode.Parse("""{"maxStepsPerDay":1e400}""")).MaxStepsPerDay);

    [TestMethod(DisplayName = "既定値は丸めても変わらない")]
    public void DefaultIsStable()
    {
        var d = Json.Node(ConfigRules.Default(), StateJson.Default.Config);
        Golden.AssertSame(d, Json.Node(ConfigRules.Normalize(d?.DeepClone()), StateJson.Default.Config), "default");
    }
}
