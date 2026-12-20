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

    [TestMethod(DisplayName = "桁あふれの数は既定に戻す (JS では Infinity で範囲の外)")]
    public void Overflow() => Assert.AreEqual(30, ConfigRules.Normalize(JsonNode.Parse("""{"maxStepsPerDay":1e400}""")).MaxStepsPerDay);

    [TestMethod(DisplayName = "既定値は丸めても変わらない")]
    public void DefaultIsStable()
    {
        var d = Json.Node(ConfigRules.Default(), StateJson.Default.Config);
        Golden.AssertSame(d, Json.Node(ConfigRules.Normalize(d?.DeepClone()), StateJson.Default.Config), "default");
    }
}
