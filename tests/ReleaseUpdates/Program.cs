using System.Text.Json;
using Infershot;

var installed = new Version(2, 1, 0, 0);
var release = JsonSerializer.Deserialize<ReleaseUpdates.Release>(
    """
    {
      "tag_name": "v2.2",
      "draft": false,
      "prerelease": false,
      "assets": [{ "name": "Infershot-Setup-2.2-x64.exe", "state": "uploaded" }]
    }
    """,
    new JsonSerializerOptions(JsonSerializerDefaults.Web))!;

var update = ReleaseUpdates.Evaluate(release, installed);
Check("2.1 detects stable v2.2", update?.Version == new Version(2, 2));
Check("update points to the v2.2 release page",
    update?.Page.AbsoluteUri == "https://github.com/inferixon/infertools-infershot/releases/tag/v2.2");

var sameVersion = release with { Tag = "v2.1", Assets = [new("Infershot-Setup-2.1-x64.exe", "uploaded")] };
CheckIgnored("same version", sameVersion);
CheckIgnored("draft", release with { Draft = true });
CheckIgnored("prerelease", release with { Prerelease = true });
CheckIgnored("tag without v", release with { Tag = "2.2" });
CheckIgnored("missing installer", release with { Assets = [] });
CheckIgnored("installer named for a different version", release with { Assets = sameVersion.Assets });
CheckIgnored("installer upload is incomplete", release with { Assets = [new("Infershot-Setup-2.2-x64.exe", "new")] });

void CheckIgnored(string name, ReleaseUpdates.Release candidate) =>
    Check($"ignores {name}", ReleaseUpdates.Evaluate(candidate, installed) is null);

static void Check(string name, bool passed)
{
    if (!passed) throw new InvalidOperationException($"FAIL: {name}");
    Console.WriteLine($"PASS: {name}");
}
