using System.Text.Json.Nodes;
using Ashi.Legs;

namespace Ashi.Tests;

[TestClass]
public sealed class PapersTests
{
    private static readonly Ashi.Core.Config Cfg = Net.Cfg(100_000);

    [TestMethod(DisplayName = "invertedToText: OpenAlex の要旨を文に戻す")]
    public void Inverted()
    {
        Assert.AreEqual("Unihemispheric sleep is", Papers.InvertedToText(JsonNode.Parse("""{"sleep":[1],"Unihemispheric":[0],"is":[2]}""")));
        Assert.AreEqual("", Papers.InvertedToText(null));
    }

    [TestMethod(DisplayName = "find_papers: Europe PMC と OpenAlex を合わせ、同じ論文には公開版の先だけ足す")]
    public async Task FindMerges()
    {
        var (h, deps) = Net.Prefix(
            ("https://www.ebi.ac.uk/europepmc/webservices/rest/search", () => Res.Json(JsonNode.Parse("""
                {"resultList":{"result":[{"title":"Eye state asymmetry","pubYear":"2019","doi":"10.1371/journal.pone.0217025","pmcid":"PMC6546242","isOpenAccess":"Y","abstractText":"<p>USWS is unique</p>"}]}}
                """))),
            ("https://api.openalex.org/works", () => Res.Json(JsonNode.Parse("""
                {"results":[
                  {"title":"Eye state asymmetry","doi":"https://doi.org/10.1371/journal.pone.0217025","open_access":{"is_oa":true,"oa_url":"https://journals.plos.org/x.pdf"}},
                  {"title":"Paywalled one","publication_year":2018,"doi":"https://doi.org/10.1016/j.cub.2018.01.001","open_access":{"is_oa":false}}
                ]}
                """))));
        var find = Papers.PaperTools(Cfg, deps)[0];
        var output = await find.Call(new JsonObject { ["query"] = "unihemispheric sleep fur seal" });
        Assert.Contains("read_paper に pmcid \"PMC6546242\"", output);
        Assert.Contains("USWS is unique", output);
        Assert.Contains("↳ Eye state asymmetry の公開版: https://journals.plos.org/x.pdf", output);
        Assert.Contains("Paywalled one", output);
        Assert.Contains(x => x.Contains("europepmc", StringComparison.Ordinal), h.Hits);
    }

    [TestMethod(DisplayName = "find_papers: どちらの検索からも返事が無いのは、見つからないのと分ける")]
    public async Task FindPapersDown()
    {
        Task<string> Find(int epmc, int openAlex)
        {
            var (_, deps) = Net.Prefix(
                ("https://www.ebi.ac.uk/", () => Res.Text("x", status: epmc)),
                ("https://api.openalex.org/", () => Res.Text("x", status: openAlex)));
            return Papers.PaperTools(Cfg, deps)[0].Call(new JsonObject { ["query"] = "q" });
        }
        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => Find(503, 429));
        Assert.StartsWith("見つからない", await Find(503, 404));
    }

    [TestMethod(DisplayName = "find_papers: DOI なら DOI で引く")]
    public async Task FindByDoi()
    {
        var (h, deps) = Net.Prefix();
        var find = Papers.PaperTools(Cfg, deps)[0];
        await find.Call(new JsonObject { ["query"] = "https://doi.org/10.1016/J.CUB.2018.01.001" });
        Assert.AreEqual("https://api.openalex.org/works/doi:10.1016%2Fj.cub.2018.01.001", h.Hits.Find(x => x.Contains("openalex", StringComparison.Ordinal)));
        var epmc = h.Hits.Find(x => x.Contains("europepmc", StringComparison.Ordinal));
        Assert.IsNotNull(epmc);
        Assert.Contains("DOI:\"10.1016/j.cub.2018.01.001\"", Uri.UnescapeDataString(epmc));
    }

    [TestMethod(DisplayName = "read_paper: PMCID なら Europe PMC の本文を読む")]
    public async Task ReadPmcid()
    {
        var (_, deps) = Net.Prefix(
            ("https://www.ebi.ac.uk/europepmc/webservices/rest/PMC6546242/fullTextXML",
                () => Res.Text("<article><body><p>Fur seals sleep with one hemisphere.</p></body></article>", "application/xml")));
        var read = Papers.PaperTools(Cfg, deps)[1];
        Assert.Contains("Fur seals sleep with one hemisphere.", await read.Call(new JsonObject { ["pmcid"] = "pmc6546242", ["url"] = "" }));
    }

    [TestMethod(DisplayName = "read_paper: 読めなければ、ほかの公開版を探すよう返す")]
    public async Task ReadFails()
    {
        var (_, deps) = Net.Prefix();
        var read = Papers.PaperTools(Cfg, deps)[1];
        Assert.Contains("404", await read.Call(new JsonObject { ["pmcid"] = "", ["url"] = "https://www.cell.com/x" }));
        Assert.Contains("どちらか", await read.Call(new JsonObject { ["pmcid"] = "", ["url"] = "" }));
    }

    [TestMethod(DisplayName = "PMC の本文の読み方: Europe PMC が返さない著者稿は NCBI BioC で読む(参考文献は落とす)")]
    public async Task ReadBioc()
    {
        var (h, deps) = Net.Prefix(
            ("https://www.ebi.ac.uk/europepmc/webservices/rest/PMC8670325/fullTextXML", () => Res.Json(JsonNode.Parse("""{"error":"x"}"""), 500)),
            ("https://www.ncbi.nlm.nih.gov/research/bionlp/RESTful/pmcoa.cgi/BioC_json/PMC8670325/unicode", () => Res.Json(JsonNode.Parse("""
                [{"documents":[{"passages":[
                  {"infons":{"section_type":"TITLE"},"text":"Fur Seals Suppress REM Sleep"},
                  {"infons":{"section_type":"RESULTS"},"text":"Brain temperature did not change."},
                  {"infons":{"section_type":"REF"},"text":"Siegel JM (2009) ..."}
                ]}]}]
                """))));
        var read = Papers.PaperTools(Cfg, deps)[1];
        var output = await read.Call(new JsonObject { ["pmcid"] = "PMC8670325", ["url"] = "" });
        Assert.Contains("NCBI BioC", output);
        Assert.Contains("## RESULTS\nBrain temperature did not change.", output);
        Assert.DoesNotContain("Siegel JM (2009)", output);
        Assert.DoesNotContain(x => new Uri(x).Authority == "pmc.ncbi.nlm.nih.gov", h.Hits);
    }

    [TestMethod(DisplayName = "PMC の本文の読み方: どこでも読めなければ、当たった先を並べて返す")]
    public async Task ReadNowhere()
    {
        var (_, deps) = Net.Prefix();
        var read = Papers.PaperTools(Cfg, deps)[1];
        Assert.Contains("Europe PMC 404、NCBI BioC 404、PMC 404", await read.Call(new JsonObject { ["pmcid"] = "PMC1", ["url"] = "" }));
    }
}
