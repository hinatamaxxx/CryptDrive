using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// Deterministic Code-to-Documentation Truth Verifier (Poteto Pyramid Layer 2).
/// Mechanically cross-checks real C# constants, runtime network hosts, local disk paths,
/// WPF UI control strings, JSON-LD blocks, and relative asset paths against all public docs
/// so AI-authored or edited prose cannot drift from actual C# behavior.
/// </summary>
[MeaningfulVerification(VerificationTier.Gate, zone: "Z5_StaticArchPackagingAndLegal")]
public sealed class DocsCodeTruthInvariantTests
{
    private static readonly string RepoRoot = FindRepoRoot();

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CryptDrive.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Repository root (CryptDrive.slnx) not found.");
    }

    private static string Rel(string fullPath) => Path.GetRelativePath(RepoRoot, fullPath).Replace('\\', '/');

    private static IReadOnlyList<string> AllDocsHtmlFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepoRoot, "docs"), "*.html", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static IEnumerable<(string Path, string Text)> AllJapanesePublicProseTargets(bool excludeAuthComplete = false)
    {
        foreach (var p in AllDocsHtmlFiles())
        {
            if (excludeAuthComplete && Path.GetFileName(p).Equals("auth-complete.html", StringComparison.OrdinalIgnoreCase))
                continue;
            yield return (Rel(p), ExtractJapaneseAndSharedHtml(File.ReadAllText(p)));
        }

        yield return ("README.md", File.ReadAllText(Path.Combine(RepoRoot, "README.md")));
        yield return ("docs/llms.txt", File.ReadAllText(Path.Combine(RepoRoot, "docs", "llms.txt")));

        // Support both private dev tree (docs/agent-setup-guide.md) and exported public tree (root AGENTS.md)
        var devSetupGuide = Path.Combine(RepoRoot, "docs", "agent-setup-guide.md");
        var pubAgentsGuide = Path.Combine(RepoRoot, "AGENTS.md");
        if (File.Exists(devSetupGuide))
            yield return ("docs/agent-setup-guide.md", File.ReadAllText(devSetupGuide));
        else if (File.Exists(pubAgentsGuide))
            yield return ("AGENTS.md", File.ReadAllText(pubAgentsGuide));

        // Private dev tree includes Microsoft Store listing JSONs and spec (excluded from public repo export)
        var jaStoreListing = Path.Combine(RepoRoot, "specs", "store-listings", "ja-jp.json");
        if (File.Exists(jaStoreListing))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jaStoreListing));
            yield return ("specs/store-listings/ja-jp.json", ExtractStoreListingText(doc.RootElement));
        }

        var storeListingSpec = Path.Combine(RepoRoot, "specs", "MICROSOFT-STORE-LISTING.md");
        if (File.Exists(storeListingSpec))
            yield return ("specs/MICROSOFT-STORE-LISTING.md", File.ReadAllText(storeListingSpec));
    }

    private static string ExtractStoreListingText(JsonElement root)
    {
        var parts = new List<string>();
        foreach (var prop in new[] { "short", "description", "whatsNew", "addonTitle", "addonDescription" })
            if (root.TryGetProperty(prop, out var el) && el.ValueKind == JsonValueKind.String)
                parts.Add(el.GetString() ?? "");

        foreach (var arrProp in new[] { "features", "keywords", "trailers" })
            if (root.TryGetProperty(arrProp, out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var item in arr.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String)
                        parts.Add(item.GetString() ?? "");

        if (root.TryGetProperty("screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array)
        {
            foreach (var shot in shots.EnumerateArray())
            {
                if (shot.ValueKind != JsonValueKind.Object) continue;
                if (shot.TryGetProperty("caption", out var cap) && cap.ValueKind == JsonValueKind.String)
                    parts.Add(cap.GetString() ?? "");
                if (shot.TryGetProperty("alt", out var alt) && alt.ValueKind == JsonValueKind.String)
                    parts.Add(alt.GetString() ?? "");
            }
        }

        return string.Join("\n", parts);
    }

    private static int GetNestedDokanIntConstant(string constantName)
    {
        var field = typeof(DokanUsbDriveProvider)
            .GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            .Single(f => f.IsLiteral && f.Name == constantName);
        return Convert.ToInt32(field.GetRawConstantValue());
    }

    /// <summary>
    /// Deterministically strips non-Japanese <c>data-pane="..."</c> subtrees (with exact nested HTML tag depth
    /// balancing) and non-JSON-LD <c>&lt;script&gt;</c> blocks (foreign-language I18N maps), preserving all Japanese
    /// prose, shared markup, <c>&lt;meta&gt;</c> tags, and <c>application/ld+json</c> structured data.
    /// </summary>
    private static string ExtractJapaneseAndSharedHtml(string html)
    {
        var nonJaSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "en", "zh-Hans", "zh-Hant", "ko", "es", "pt-BR", "fr", "de", "id", "th", "vi"
        };

        // Strip executable JS (<script> without application/ld+json) so foreign I18N maps do not mask Japanese checks
        var withoutJs = Regex.Replace(
            html,
            @"<script\b(?![^>]*\btype\s*=\s*[""']application/ld\+json[""'])[^>]*>.*?</script>",
            "",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        var tagRegex = new Regex(@"<(?<close>/)?(?<tag>[a-zA-Z][a-zA-Z0-9:-]*)\b(?<attrs>[^>]*)>", RegexOptions.Singleline);
        var voidTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"
        };

        var sb = new System.Text.StringBuilder(withoutJs.Length);
        int cursor = 0;
        string? skipTag = null;
        int skipDepth = 0;

        foreach (Match m in tagRegex.Matches(withoutJs))
        {
            bool isClose = m.Groups["close"].Success;
            string tag = m.Groups["tag"].Value;
            string attrs = m.Groups["attrs"].Value;
            bool selfClosing = attrs.TrimEnd().EndsWith("/", StringComparison.Ordinal) || voidTags.Contains(tag);

            if (skipTag is null)
            {
                if (!isClose)
                {
                    var paneMatch = Regex.Match(attrs, @"\bdata-pane\s*=\s*[""'](?<lang>[^""']+)[""']", RegexOptions.IgnoreCase);
                    if (paneMatch.Success && nonJaSet.Contains(paneMatch.Groups["lang"].Value))
                    {
                        sb.Append(withoutJs, cursor, m.Index - cursor);
                        if (selfClosing)
                        {
                            cursor = m.Index + m.Length;
                        }
                        else
                        {
                            skipTag = tag;
                            skipDepth = 1;
                            cursor = m.Index + m.Length;
                        }
                        continue;
                    }
                }
            }
            else
            {
                if (tag.Equals(skipTag, StringComparison.OrdinalIgnoreCase))
                {
                    if (isClose)
                    {
                        skipDepth--;
                        if (skipDepth == 0)
                        {
                            skipTag = null;
                            cursor = m.Index + m.Length;
                        }
                    }
                    else if (!selfClosing)
                    {
                        skipDepth++;
                    }
                }
            }
        }

        if (skipTag is null && cursor < withoutJs.Length)
            sb.Append(withoutJs, cursor, withoutJs.Length - cursor);

        return sb.ToString();
    }

    // ---------------------------------------------------------------- 1. Outbound Network Hosts (src/ ⊆ privacy.html)

    [Fact]
    public void Every_runtime_network_host_in_CSharp_source_is_disclosed_in_privacy_policy_and_zero_false_no_outbound_claims()
    {
        var privacyHtml = File.ReadAllText(Path.Combine(RepoRoot, "docs", "privacy.html"));
        var jaPrivacy = ExtractJapaneseAndSharedHtml(privacyHtml);

        // Browser-only user navigation / OSS attribution hosts that the app never sends background API telemetry/tokens to.
        var browserOrNoticeAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "schemas.microsoft.com",
            "github.com",
            "apps.microsoft.com",
            "console.cloud.google.com",
            "developers.google.com",
            "chromewebstore.google.com",
            "chromium.googlesource.com",
            "docs.cryptomator.org",
            "forms.gle",
            "docs.google.com",
            "myaccount.google.com",
            "localhost",
            "example.com"
        };

        var srcDir = Path.Combine(RepoRoot, "src", "CryptDrive");
        var csFiles = Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

        var urlRegex = new Regex(@"https?://(?<host>[a-zA-Z0-9][a-zA-Z0-9.\-]*\.[a-zA-Z0-9]+|127\.0\.0\.1)", RegexOptions.IgnoreCase);
        var undisclosed = new List<string>();

        foreach (var csPath in csFiles)
        {
            var code = ArchitectureInvariantTests.WithoutComments(File.ReadAllText(csPath));
            foreach (Match m in urlRegex.Matches(code))
            {
                var host = m.Groups["host"].Value;
                if (browserOrNoticeAllowlist.Contains(host)) continue;

                // googleapis.com wildcard or exact host disclosure in privacy.html
                var disclosed = privacyHtml.Contains(host, StringComparison.OrdinalIgnoreCase)
                    || (host.EndsWith(".googleapis.com", StringComparison.OrdinalIgnoreCase)
                        && privacyHtml.Contains("googleapis.com", StringComparison.OrdinalIgnoreCase));
                if (!disclosed)
                    undisclosed.Add($"{Rel(csPath)}: runtime network host '{host}' is not disclosed in docs/privacy.html");
            }
        }

        Assert.True(undisclosed.Count == 0, string.Join(Environment.NewLine, undisclosed.Distinct()));

        // Ban false "never sent outside PC" claims in Japanese docs & README
        var falseOutboundClaims = new[]
        {
            "外へ送信されず",
            "外部へ送信されず",
            "外部に送信されず",
            "オンメモリ",
            "メモリ（RAM）上で完結",
            "SSD 書き込みを一切"
        };

        var claimViolations = new List<string>();
        foreach (var (path, text) in AllJapanesePublicProseTargets())
        {
            foreach (var claim in falseOutboundClaims)
            {
                if (text.Contains(claim, StringComparison.Ordinal))
                    claimViolations.Add($"{path}: contains false absolute storage/network claim '{claim}'");
            }
        }

        Assert.True(claimViolations.Count == 0, string.Join(Environment.NewLine, claimViolations));
        Assert.Contains("oauth2.googleapis.com", jaPrivacy, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("サードパーティ製のアプリとサービス", jaPrivacy, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- 2. Local Disk Paths vs C# Symbols

    [Fact]
    public void All_local_disk_storage_paths_in_CSharp_are_disclosed_in_privacy_policy()
    {
        var jaPrivacy = ExtractJapaneseAndSharedHtml(File.ReadAllText(Path.Combine(RepoRoot, "docs", "privacy.html")));

        // Verify OpenedFiles.Folder leaf name directly via C# symbol!
        var tempExtractLeaf = Path.GetFileName(OpenedFiles.Folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        Assert.Equal("CryptDrive-open", tempExtractLeaf);
        Assert.Contains(tempExtractLeaf, jaPrivacy, StringComparison.Ordinal);

        // Verify DemoVault local ciphertext cache folder name directly against DemoVault.CanonicalBaseUrl!
        Assert.Contains("demo-vault", DemoVault.CanonicalBaseUrl, StringComparison.Ordinal);
        Assert.Contains(@"%LOCALAPPDATA%\CryptDrive\demo-vault", jaPrivacy, StringComparison.OrdinalIgnoreCase);

        foreach (var requiredStorageDisclosure in new[]
        {
            @"%APPDATA%\CryptDrive",
            @"%LOCALAPPDATA%\CryptDrive",
            @"%USERPROFILE%\CryptDrive",
            "google-client.json",
            "settings.json"
        })
        {
            Assert.Contains(requiredStorageDisclosure, jaPrivacy, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- 3. C# Byte/Format Constants vs Docs

    [Fact]
    public void Byte_thresholds_and_format_constants_in_docs_match_real_CSharp_constants()
    {
        // Direct compile-time check against real C# constants in VaultDokanOperations & CryptomatorFormat!
        Assert.Equal(16 * 1024 * 1024, VaultDokanOperations.RamBufferThreshold);
        Assert.Equal(220, CryptomatorFormat.ShorteningThreshold);

        var stale16MbRegex = new Regex(@"(?<![0-9A-Za-z])16\s*MB(?![A-Za-z])");

        var violations = new List<string>();
        foreach (var (path, text) in AllJapanesePublicProseTargets(excludeAuthComplete: true))
        {
            if (stale16MbRegex.IsMatch(text))
                violations.Add($"{path}: uses '16 MB' instead of exact C# RamBufferThreshold '16 MiB' (16,777,216 bytes)");
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    // ---------------------------------------------------------------- 4. Real WPF UI Labels & Zero Hallucinated Guarantees

    [Fact]
    public void Quoted_UI_controls_and_behavioral_claims_match_real_WPF_code_without_hallucinations()
    {
        var srcDir = Path.Combine(RepoRoot, "src", "CryptDrive");
        var allCsText = string.Join("\n", Directory.EnumerateFiles(srcDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Select(File.ReadAllText));

        // Every canonical UI control string we cite in Japanese docs MUST exist in real C# source!
        foreach (var realUiLabel in new[]
        {
            "PCへ保存…",
            "仮想 USB ドライブとしてマウント",
            "製品版を購入…",
            "購入を復元",
            "Google アカウントを追加…",
            "回復キー（バックアップキー）を表示して保存する（推奨）"
        })
        {
            Assert.Contains(realUiLabel, allCsText, StringComparison.Ordinal);
        }

        // Mechanically ban hallucinated UI labels and false behavioral guarantees across Japanese docs & README
        var bannedHallucinations = new[]
        {
            "「PC へ保存」",
            "「PCへ保存」",
            "「アカウントを追加」",
            "「表示 → 隠しファイル",
            "約 2 秒以内に自動検知",
            "約2秒以内に自動検知",
            "2 秒以内に自動検出",
            "暗号化ファイル（.c9r）だけが保存",
            ".c9r だけが保存",
            ".c9r しか残らない",
            "（.c9r）しか残らない"
        };

        var violations = new List<string>();
        foreach (var (path, text) in AllJapanesePublicProseTargets())
        {
            foreach (var bad in bannedHallucinations)
            {
                if (text.Contains(bad, StringComparison.Ordinal))
                    violations.Add($"{path}: contains hallucinated UI label or false guarantee '{bad}'");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    // ---------------------------------------------------------------- 5. JSON-LD Syntax & Full Relative Link/Asset Resolution (./ and ../)

    [Fact]
    public void Every_JsonLd_block_parses_and_every_relative_link_or_media_exists_on_disk()
    {
        var jsonLdRegex = new Regex(@"<script\s+type=[""']application/ld\+json[""'][^>]*>(?<json>.*?)</script>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var scriptBlockRegex = new Regex(@"<script\b[^>]*>.*?</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        var relRefRegex = new Regex(@"<(?:a|link|img|video|source|use)\b[^>]*\b(?:href|src)\s*=\s*[""'](?<target>\.\.?/[^""'#?]+)", RegexOptions.IgnoreCase);
        var clipBaseRegex = new Regex(@"\bdata-clip-base\s*=\s*[""'](?<base>\.\.?/[^""']+)[""']", RegexOptions.IgnoreCase);

        var violations = new List<string>();
        foreach (var htmlPath in AllDocsHtmlFiles())
        {
            var relDoc = Rel(htmlPath);
            var baseDir = Path.GetDirectoryName(htmlPath)!;
            var html = File.ReadAllText(htmlPath);
            var markupWithoutScripts = scriptBlockRegex.Replace(html, "");

            foreach (Match jm in jsonLdRegex.Matches(html))
            {
                try
                {
                    using var doc = JsonDocument.Parse(jm.Groups["json"].Value);
                    VerifyFaqJsonLdMatchesVisibleJapaneseHeadings(doc.RootElement, html, relDoc, violations);
                }
                catch (JsonException ex)
                {
                    violations.Add($"{relDoc}: invalid JSON-LD: {ex.Message}");
                }
            }

            foreach (Match m in relRefRegex.Matches(markupWithoutScripts))
            {
                var target = m.Groups["target"].Value;
                var resolved = Path.GetFullPath(Path.Combine(baseDir, target.Replace('/', Path.DirectorySeparatorChar)));
                if (target.EndsWith("/", StringComparison.Ordinal))
                    resolved = Path.Combine(resolved, "index.html");
                if (!File.Exists(resolved) && !Directory.Exists(resolved))
                    violations.Add($"{relDoc}: missing relative target '{target}' -> '{Rel(resolved)}'");
            }

            foreach (Match cm in clipBaseRegex.Matches(html))
            {
                var clipBase = cm.Groups["base"].Value;
                foreach (var suffix in new[] { "-ja-light.mp4", "-ja-dark.mp4" })
                {
                    var resolved = Path.GetFullPath(Path.Combine(baseDir, (clipBase + suffix).Replace('/', Path.DirectorySeparatorChar)));
                    if (!File.Exists(resolved))
                        violations.Add($"{relDoc}: missing video clip '{clipBase + suffix}'");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    private static void VerifyFaqJsonLdMatchesVisibleJapaneseHeadings(
        JsonElement root,
        string fullHtml,
        string relDoc,
        List<string> violations)
    {
        var faqNodes = new List<JsonElement>();
        if (root.ValueKind == JsonValueKind.Object)
        {
            if (root.TryGetProperty("@type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "FAQPage")
                faqNodes.Add(root);
            if (root.TryGetProperty("@graph", out var g) && g.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in g.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object
                        && item.TryGetProperty("@type", out var it)
                        && it.ValueKind == JsonValueKind.String
                        && it.GetString() == "FAQPage")
                    {
                        faqNodes.Add(item);
                    }
                }
            }
        }

        if (faqNodes.Count == 0) return;

        var jaHtml = ExtractJapaneseAndSharedHtml(fullHtml);
        var questionHeadings = Regex.Matches(jaHtml, @"<(?:summary|h3|h4|dt)\b[^>]*>(.*?)</(?:summary|h3|h4|dt)>", RegexOptions.IgnoreCase | RegexOptions.Singleline)
            .Select(m => NormalizeHtmlText(m.Groups[1].Value))
            .Where(s => s.Length > 0)
            .ToList();

        foreach (var faq in faqNodes)
        {
            // Only enforce against Japanese FAQPage nodes (containing Japanese kana/kanji)
            if (!faq.TryGetProperty("mainEntity", out var entities) || entities.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var q in entities.EnumerateArray())
            {
                if (!q.TryGetProperty("name", out var n) || n.ValueKind != JsonValueKind.String) continue;
                var qName = NormalizeHtmlText(n.GetString() ?? "");
                if (qName.Length == 0 || !Regex.IsMatch(qName, @"[\u3040-\u30FF\u4E00-\u9FFF]")) continue;
                if (!questionHeadings.Any(s => s.Contains(qName, StringComparison.Ordinal) || qName.Contains(s, StringComparison.Ordinal)))
                    violations.Add($"{relDoc}: Japanese JSON-LD FAQ question '{qName}' does not match any visible <summary>/<h3>/<h4>/<dt> in Japanese HTML");
            }
        }
    }

    // ---------------------------------------------------------------- 6. Microsoft Store Listings (12 Locales)

    [Fact]
    public void Store_listings_all_12_locales_match_code_constants_UI_labels_and_character_limits()
    {
        var specsDir = Path.Combine(RepoRoot, "specs");
        var listingsDir = Path.Combine(specsDir, "store-listings");
        if (!Directory.Exists(specsDir)) return; // Public snapshot tree omits specs/
        Assert.True(Directory.Exists(listingsDir), $"Development repository has specs/ but is missing '{listingsDir}'.");

        Assert.Equal(16 * 1024 * 1024, VaultDokanOperations.RamBufferThreshold);

        var expectedLocales = new (string Locale, string? LocFile)[]
        {
            ("ja-jp", null),
            ("en-us", "en.json"),
            ("zh-cn", "zh-Hans.json"),
            ("zh-tw", "zh-Hant.json"),
            ("ko-kr", "ko.json"),
            ("es-es", "es.json"),
            ("pt-br", "pt-BR.json"),
            ("fr-fr", "fr.json"),
            ("de-de", "de.json"),
            ("id-id", "id.json"),
            ("th-th", "th.json"),
            ("vi-vn", "vi.json")
        };

        var stale16MbRegex = new Regex(@"(?<![0-9A-Za-z])16\s*(?:MB|Mo)(?![A-Za-z])");
        var bannedNavPaneTerms = new[]
        {
            "navigation pane",
            "导航窗格",
            "瀏覽窗格",
            "탐색 창",
            "panel de navegación",
            "painel de navegação",
            "volet de navigation",
            "navigationsbereich",
            "panel navigasi",
            "บานหน้าต่างนำทาง",
            "ngăn điều hướng"
        };

        var locDir = Path.Combine(RepoRoot, "src", "CryptDrive", "Localization");
        var violations = new List<string>();

        foreach (var (locale, locFile) in expectedLocales)
        {
            var path = Path.Combine(listingsDir, $"{locale}.json");
            if (!File.Exists(path))
            {
                violations.Add($"{locale}: missing specs/store-listings/{locale}.json");
                continue;
            }

            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;

            void CheckLimit(string field, string value, int maxUtf16)
            {
                var crlfLength = value.Replace("\r\n", "\n").Replace("\n", "\r\n").Length;
                if (string.IsNullOrWhiteSpace(value))
                    violations.Add($"{locale}: {field} is empty");
                else if (crlfLength > maxUtf16)
                    violations.Add($"{locale}: {field} exceeds CRLF UTF-16 limit ({crlfLength} > {maxUtf16})");
            }

            var shortDesc = root.GetProperty("short").GetString() ?? "";
            var description = root.GetProperty("description").GetString() ?? "";
            var whatsNew = root.GetProperty("whatsNew").GetString() ?? "";
            var addonDescription = root.GetProperty("addonDescription").GetString() ?? "";

            CheckLimit("short", shortDesc, 270);
            CheckLimit("description", description, 10_000);
            CheckLimit("whatsNew", whatsNew, 1_500);
            CheckLimit("addonDescription", addonDescription, 200);

            int featIdx = 0;
            foreach (var f in root.GetProperty("features").EnumerateArray())
                CheckLimit($"features[{featIdx++}]", f.GetString() ?? "", 200);

            int kwIdx = 0;
            foreach (var kw in root.GetProperty("keywords").EnumerateArray())
                CheckLimit($"keywords[{kwIdx++}]", kw.GetString() ?? "", 40);

            int shotIdx = 0;
            foreach (var shot in root.GetProperty("screenshots").EnumerateArray())
            {
                var file = shot.GetProperty("file").GetString() ?? "";
                var caption = shot.GetProperty("caption").GetString() ?? "";
                var alt = shot.GetProperty("alt").GetString() ?? "";
                CheckLimit($"screenshots[{shotIdx}].caption", caption, 200);
                CheckLimit($"screenshots[{shotIdx}].alt", alt, 200);
                shotIdx++;

                if (locFile is not null && file.Equals("Screenshot-2-vault.png", StringComparison.OrdinalIgnoreCase))
                {
                    var combinedShot = (caption + "\n" + alt).ToLowerInvariant();
                    foreach (var bad in bannedNavPaneTerms)
                    {
                        if (combinedShot.Contains(bad, StringComparison.Ordinal))
                            violations.Add($"{locale}: Screenshot-2-vault.png still mentions obsolete '{bad}'");
                    }
                }
            }

            var allText = ExtractStoreListingText(root);
            if (stale16MbRegex.IsMatch(allText))
                violations.Add($"{locale}: uses '16 MB' / '16 Mo' instead of exact '16 MiB'");
            if (!description.Contains("16 MiB", StringComparison.Ordinal))
                violations.Add($"{locale}: description is missing '16 MiB'");

            string expectedSaveToPc;
            if (locFile is null)
            {
                expectedSaveToPc = "PCへ保存…";
            }
            else
            {
                using var locDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(locDir, locFile)));
                expectedSaveToPc = locDoc.RootElement.GetProperty("PCへ保存…").GetString()
                    ?? throw new InvalidOperationException($"{locFile}: missing 'PCへ保存…' translation");
            }

            if (!expectedSaveToPc.EndsWith("…", StringComparison.Ordinal))
                violations.Add($"{locale}: Localization UI label '{expectedSaveToPc}' does not end with ellipsis '…'");
            if (!description.Contains(expectedSaveToPc, StringComparison.Ordinal))
                violations.Add($"{locale}: description does not contain exact ellipsis UI label '{expectedSaveToPc}'");
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    // ---------------------------------------------------------------- 7. WORKFLOW.md Hygiene & Public Export Exclusion

    [Fact]
    public void Workflow_map_exists_stays_compact_and_is_excluded_from_public_export()
    {
        var specsDir = Path.Combine(RepoRoot, "specs");
        if (!Directory.Exists(specsDir)) return; // Public snapshot tree omits WORKFLOW.md and specs/

        var workflowPath = Path.Combine(RepoRoot, "WORKFLOW.md");
        Assert.True(File.Exists(workflowPath), "Dev repository root must contain WORKFLOW.md.");
        var lines = File.ReadAllLines(workflowPath);
        Assert.True(lines.Length <= 85, $"WORKFLOW.md must stay <= 85 lines (actual: {lines.Length}).");

        var syncScriptPath = Path.Combine(specsDir, "tools", "Sync-PublicRepository.ps1");
        Assert.True(File.Exists(syncScriptPath), "specs/tools/Sync-PublicRepository.ps1 must exist in dev repository.");
        var syncScript = File.ReadAllText(syncScriptPath);
        Assert.Contains("WORKFLOW\\.md", syncScript, StringComparison.Ordinal);
        Assert.Contains("WORKFLOW.md", syncScript, StringComparison.Ordinal);
    }

    private static string NormalizeHtmlText(string raw)
    {
        var stripped = Regex.Replace(raw, @"<[^>]+>", " ");
        stripped = System.Net.WebUtility.HtmlDecode(stripped);
        return Regex.Replace(stripped, @"\s+", " ").Trim();
    }
}
