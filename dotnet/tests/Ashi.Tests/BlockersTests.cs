using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.Helpers;

namespace Ashi.Tests;

/// <summary>
/// tests/blockers.test.ts のうち blockers.ts を直接呼ぶもの (step・crawl・chat・claudeBlockage・答えの形は
/// それぞれの組のモジュールを通すので写していない)
/// </summary>
[TestClass]
public sealed class BlockersTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 24, 12, 0, 0, TimeSpan.Zero);

    [TestMethod(DisplayName = "raiseBlocker: 初めてのときだけ知らせ、片づいた後にまた起きたらまた知らせる")]
    public async Task RaiseBlocker()
    {
        var store = FreshStore();
        try
        {
            var sent = new List<string>();
            Task Notify(string t)
            {
                sent.Add(t);
                return Task.CompletedTask;
            }
            var b = new Blockage { Key = "feed:x", Title = "X を読む鍵が無い", Remedy = "鍵を作る" };
            Assert.IsTrue(await Blockers.RaiseBlocker(store, "feed", b, Now, Notify));
            Assert.IsFalse(await Blockers.RaiseBlocker(store, "feed", b, Now, Notify));
            Assert.HasCount(1, sent);
            Assert.Contains("鍵を作る", sent[0]);
            Assert.AreEqual(2, Blockers.OpenBlockers(store)[0].Count);

            Blockers.ResolveBlockers(store, "feed:x", Now);
            Assert.IsEmpty(Blockers.OpenBlockers(store));
            await Blockers.RaiseBlocker(store, "feed", b, Now, Notify);
            Assert.HasCount(2, sent);
            Assert.AreEqual(1, Blockers.OpenBlockers(store)[0].Count);
        }
        finally
        {
            Directory.Delete(store.Home, true);
        }
    }

    [TestMethod(DisplayName = "fetchBlockage: ログインや締め出しは知らせ、それ以外の失敗は知らせない")]
    public void FetchBlockage()
    {
        var denied = Blockers.FetchBlockage("example.com", 403);
        Assert.IsNotNull(denied);
        Assert.AreEqual("fetch:example.com", denied.Key);
        Assert.IsNull(Blockers.FetchBlockage("example.com", 404));
        var priv = Blockers.FetchBlockage("", "private");
        Assert.IsNotNull(priv);
        Assert.AreEqual("fetch:private", priv.Key);
    }

    [TestMethod(DisplayName = "chat と弾かれたこと: いま弾かれていることを頭に見せる (blockersText の部分)")]
    public async Task BlockersText()
    {
        var store = FreshStore();
        try
        {
            await Blockers.RaiseBlocker(store, "feed", new Blockage { Key = "feed:x", Title = "X を読む鍵が無い", Remedy = "r" }, Now, _ => Task.CompletedTask);
            Assert.AreEqual("- X を読む鍵が無い(1 回)", Blockers.BlockersText(store));
        }
        finally
        {
            Directory.Delete(store.Home, true);
        }
    }
}
