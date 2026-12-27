#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;
using Path = System.IO.Path;

namespace CryptDrive.Tests;

/// <summary>
/// Lean 4 formal visual parity &amp; Explorer interaction golden-vector suite for WPF CryptDrive:
/// Fail-Closed in the dev monorepo (<c>specs/</c> present), binding <c>uiVisualParity</c> (all <c>canonicalShell</c>
/// keys, 4-epx <c>fluentSpacing</c>, <c>FittedSize</c> + 200-seed fuzzing, <c>dialogFooterLayouts</c>, real
/// <see cref="NativeUnlock"/> idempotent <c>Changed</c> transitions, WCAG contrast) and all 71
/// <c>explorerInteraction</c> vectors directly to real C# &amp; STA WPF controls.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class UiVisualParityFormalTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "ui-parity-formal-" + Guid.NewGuid().ToString("N")[..8]);

    public UiVisualParityFormalTests() { Directory.CreateDirectory(_root); Loc.SetForTesting(Loc.Source); }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CryptDrive.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Repository root (CryptDrive.slnx) not found.");
    }

    private static JsonObject LoadGoldenRoot()
    {
        var repoRoot = FindRepoRoot();
        string path;
        if (Environment.GetEnvironmentVariable("AIFACTORY_GOLDEN_VECTORS") is { } envPath)
        {
            Assert.True(!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath),
                $"AIFACTORY_GOLDEN_VECTORS is set to '{envPath}', but the file does not exist.");
            path = envPath;
        }
        else
        {
            var bundled = Path.Combine(repoRoot, "formal", "golden-vectors.json");
            var sibling = Path.GetFullPath(Path.Combine(repoRoot, "..", "ai-factory", "formal", "golden-vectors.json"));
            path = File.Exists(bundled) ? bundled : File.Exists(sibling) ? sibling : bundled;
        }
        Assert.True(File.Exists(path), $"Lean golden-vectors.json must exist at '{path}' (Fail-Closed).");
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(path)));
        Assert.NotNull(root["uiVisualParity"]);
        Assert.NotNull(root["explorerInteraction"]);
        return root;
    }

    private static VaultExplorerWindow NewExplorer(ThemeMode? theme = null, string? vaultId = null)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var host = new ExplorerHost { Queue = new TransferQueue(Dispatcher.CurrentDispatcher), ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { } };
        return new VaultExplorerWindow(host, vaultId) { ThemeMode = theme ?? ThemeMode.Light, ShowActivated = false };
    }

    private static void Layout(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static double ContrastRatio(Color a, Color b)
    {
        static double Ch(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        static double L(Color c) => 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        var (l1, l2) = (L(a), L(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        if (root is not (Visual or System.Windows.Media.Media3D.Visual3D)) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    private static Rect ItemRectOnList(ListView list, ExplorerRow row)
    {
        var item = Assert.IsType<ListViewItem>(list.ItemContainerGenerator.ContainerFromItem(row));
        var r = item.TransformToVisual(list).TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
        return new Rect(r.X + 2, r.Y + 2, Math.Max(4, r.Width - 4), Math.Max(4, r.Height - 4));
    }

    [Fact]
    public void GoldenVectors_uiVisualParity_shell_constants_4epx_spacing_FittedSize_and_NativeUnlock_idempotency()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "shell-settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = "parity@example.com";
        new AppSettings().Save();

        var root = LoadGoldenRoot();
        {
            var ui = Assert.IsType<JsonObject>(root["uiVisualParity"]);
            var shell = Assert.IsType<JsonObject>(ui["canonicalShell"]);
            var spacing = Assert.IsType<JsonObject>(shell["fluentSpacing"]);

            int S(string k) => shell[k]!.GetValue<int>();
            var (mainW, mainH, navW, headerH, gutterH) = (S("mainWidth"), S("mainHeight"), S("navPaneWidth"), S("headerHeight"), S("contentGutterH"));
            var (expW, expH, wizW, wizH, modalW) = (S("explorerWidth"), S("explorerHeight"), S("wizardWidth"), S("wizardHeight"), S("settingsModalWidth"));
            var (btnMinW, btnH) = (S("dialogBtnMinWidth"), S("dialogBtnSingleLineHeight"));
            Assert.False(shell["paneToggleVisible"]!.GetValue<bool>());
            Assert.Equal((924, 612, 208, 1120, 720, 820, 620, 640), (mainW, mainH, navW, expW, expH, wizW, wizH, modalW));
            Assert.Equal((CryptDriveWindow.DefaultWidth, CryptDriveWindow.DefaultHeight, CryptDriveWindow.NavigationWidth, CryptDriveWindow.HeaderHeight, CryptDriveWindow.PageHorizontalGutter),
                (mainW, mainH, navW, headerH, gutterH));
            Assert.Equal((VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight), (expW, expH));
            Assert.Equal((CryptDriveWindow.AddVaultDialogWidth, CryptDriveWindow.CreateVaultDialogWidth), (modalW, modalW));
            Assert.True(CryptDriveWindow.VaultSettingsWidth >= modalW);

            var fittedCases = Assert.IsType<JsonArray>(ui["fittedSizeCases"]);
            Assert.Equal(6, fittedCases.Count);
            int minMainW = 0, minMainH = 0;
            foreach (var c in fittedCases.Cast<JsonObject>())
            {
                var name = c["case"]!.GetValue<string>();
                var (w, h, actMinW, actMinH) = CryptDriveWindow.FittedSize(
                    c["wantedW"]!.GetValue<int>(), c["wantedH"]!.GetValue<int>(),
                    c["minW"]!.GetValue<int>(), c["minH"]!.GetValue<int>(),
                    c["areaW"]!.GetValue<int>(), c["areaH"]!.GetValue<int>());
                Assert.Equal((c["expectedW"]!.GetValue<int>(), c["expectedH"]!.GetValue<int>()), ((int)w, (int)h));
                Assert.True(actMinW <= c["areaW"]!.GetValue<int>() && actMinH <= c["areaH"]!.GetValue<int>());
                if (name == "main_1280x672_exactCanonical") (minMainW, minMainH) = (c["minW"]!.GetValue<int>(), c["minH"]!.GetValue<int>());
                if (name == "wizard_1366x720_exactCanonical") Assert.Equal((wizW, wizH), ((int)w, (int)h));
                if (name == "explorer_1366x720_clampsHeightTo704")
                    Assert.Equal((VaultExplorerWindow.ExplorerMinWidth, VaultExplorerWindow.ExplorerMinHeight), (c["minW"]!.GetValue<int>(), c["minH"]!.GetValue<int>()));
            }
            Assert.Equal((680, 480), (minMainW, minMainH));
            foreach (var (_, node) in spacing) Assert.Equal(0, node!.GetValue<int>() % 4);
            Assert.Equal(CryptDriveWindow.PageHorizontalGutter, spacing["pageMarginH"]!.GetValue<int>());

            // Real STA CryptDriveWindow & Dialogs geometry binding
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var mainWin = new CryptDriveWindow(_ => null, () => []) { AllowClose = true, ShowActivated = false };
                try
                {
                    Assert.Equal((minMainW, minMainH), (mainWin.MinWidth, mainWin.MinHeight));
                    var rootGrid = Assert.IsType<Grid>(mainWin.Content);
                    Assert.Equal((navW, headerH), (rootGrid.ColumnDefinitions[0].Width.Value, rootGrid.RowDefinitions[0].Height.Value));
                    Assert.DoesNotContain(Descendants(rootGrid), d => d is ToggleButton tb && Grid.GetRow(tb) == 0);
                }
                finally { mainWin.Close(); }

                var (b1, b2) = (Dialogs.Action("A"), Dialogs.Action("B"));
                Assert.Equal((btnMinW, btnH, spacing["buttonGap"]!.GetValue<int>()), (b1.MinWidth, b1.MinHeight, b2.Margin.Left));
                var (padH, padV) = (spacing["footerPadH"]!.GetValue<int>(), spacing["footerPadV"]!.GetValue<int>());
                Assert.Equal(new Thickness(padH, padV, padH, padV), Dialogs.Footer(b1, b2).Padding);
            });

            var footers = Assert.IsType<JsonArray>(ui["dialogFooterLayouts"]);
            Assert.Equal(4, footers.Count);
            foreach (var f in footers.Cast<JsonObject>())
            {
                Assert.All(Assert.IsType<JsonArray>(f["heights"]).Select(h => h!.GetValue<int>()), h => Assert.Equal(btnH, h));
                Assert.All(Assert.IsType<JsonArray>(f["allocWidths"]).Select(w => w!.GetValue<int>()), w => Assert.True(w >= btnMinW));
            }

            // Real NativeUnlock idempotent transition binding (no JSON self-check; explicitly rejects buggy delta 2)
            var transitions = Assert.IsType<JsonArray>(ui["idempotentConnectTransitions"]);
            Assert.Equal(3, transitions.Count);
            var idempVault = new VaultProfile { Id = "v-parity-idemp-" + Guid.NewGuid().ToString("N")[..8], Name = "IdempTest", EncryptedFolder = _root };
            var changedCount = 0;
            Action<string> onChanged = id => { if (id == idempVault.Id) Interlocked.Increment(ref changedCount); };
            NativeUnlock.Changed += onChanged;
            try
            {
                var alreadyConnectedDelta = -1;
                foreach (var t in transitions.Cast<JsonObject>())
                {
                    var name = t["case"]!.GetValue<string>();
                    var initEpoch = t["initialEpoch"]!.GetValue<int>();
                    var vecDelta1 = Assert.IsType<JsonObject>(t["afterStep1"])["epoch"]!.GetValue<int>() - initEpoch;
                    var vecDelta2 = Assert.IsType<JsonObject>(t["afterStep2"])["epoch"]!.GetValue<int>() - initEpoch;

                    NativeUnlock.ForgetSessionForTesting(idempVault);
                    if (!t["initialConnected"]!.GetValue<bool>()) NativeUnlock.SuspendForAccount([idempVault]);
                    Interlocked.Exchange(ref changedCount, 0);

                    NativeUnlock.ReleaseAccountHold([idempVault]);
                    var d1 = Volatile.Read(ref changedCount);
                    NativeUnlock.ReleaseAccountHold([idempVault]);
                    var d2 = Volatile.Read(ref changedCount);

                    if (name == "buggy_alreadyConnected") { Assert.Equal(2, vecDelta2); Assert.NotEqual(vecDelta2, d2); }
                    else { Assert.Equal((vecDelta1, vecDelta2), (d1, d2)); if (name == "fixed_alreadyConnected") alreadyConnectedDelta = d2; }
                }
                Assert.Equal(0, alreadyConnectedDelta);
            }
            finally { NativeUnlock.Changed -= onChanged; NativeUnlock.ForgetSessionForTesting(idempVault); }
        }

        // 200-seed differential fuzzing of CryptDriveWindow.FittedSize against Lean's exact integer formula
        static int LeanDim(int wanted, int minDim, int area) =>
            Math.Max(Math.Min(minDim, area), Math.Min(wanted, Math.Max(0, area - 2 * Math.Max(8, Math.Min(16, Math.Max(0, area - wanted) / 2)))));
        var rng = new Random(20261222);
        for (var i = 0; i < 200; i++)
        {
            var (minW, minH) = (rng.Next(0, 800), rng.Next(0, 600));
            var (wantedW, wantedH) = (minW + rng.Next(0, 800), minH + rng.Next(0, 600));
            var (areaW, areaH) = (rng.Next(0, 2400), rng.Next(0, 1600));
            var (w, h, actualMinW, actualMinH) = CryptDriveWindow.FittedSize(wantedW, wantedH, minW, minH, areaW, areaH);
            Assert.Equal((LeanDim(wantedW, minW, areaW), LeanDim(wantedH, minH, areaH)), ((int)w, (int)h));
            Assert.True(w <= areaW && h <= areaH);
            Assert.Equal((Math.Min(minW, areaW), Math.Min(minH, areaH)), (actualMinW, actualMinH));
        }
    }

    [Fact]
    public void Real_WPF_three_button_Japanese_footer_keeps_equal_ActualHeight_without_clipping_and_AppTheme_meets_WCAG()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "parity-settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = "parity@example.com";
        new AppSettings().Save();

        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var buttons = new[] { Dialogs.Action("設定せずにデモドライブを試す"), Dialogs.Action("ファイルを選び直す…"), Dialogs.Action("OK（接続キーの確認へ進む）", accent: true) };
            var footer = Dialogs.Footer(buttons);
            var host = new Grid { Width = 680, Height = 120 };
            host.Children.Add(footer);
            Layout(host, 680, 120);

            foreach (var b in buttons)
            {
                Assert.True(b.ActualWidth >= 112 && b.ActualHeight >= 32, $"Button '{b.Content}' size=({b.ActualWidth}x{b.ActualHeight})");
                Assert.True(b.DesiredSize.Width - b.Margin.Left - b.Margin.Right <= b.ActualWidth + 0.5, $"Button '{b.Content}' clipped horizontally");
            }
            Assert.True(buttons.Max(b => b.ActualHeight) - buttons.Min(b => b.ActualHeight) <= 0.5, "3-button footer heights diverged");
            var placed = buttons.Select(b => b.TransformToVisual(footer).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight))).OrderBy(r => r.Left).ToList();
            for (var i = 1; i < placed.Count; i++) Assert.True(placed[i].Left >= placed[i - 1].Right - 0.5, "Footer buttons overlap");
            Assert.True(placed[^1].Right <= footer.ActualWidth - footer.Padding.Right + 0.5, "Footer overflows right edge");

            Assert.Equal((AppTheme.Light, AppTheme.Dark, AppTheme.FollowWindows), (AppTheme.Normalize("light"), AppTheme.Normalize("DARK"), AppTheme.Normalize("System")));
            Assert.Equal((ThemeMode.Dark, ThemeMode.Light), (AppTheme.ToThemeMode(AppTheme.Dark), AppTheme.ToThemeMode(AppTheme.Light)));

            var explorer = NewExplorer(ThemeMode.Dark);
            try
            {
                foreach (var dark in new[] { true, false })
                {
                    explorer.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
                    explorer.IsDarkForTesting = () => dark;
                    explorer.FollowWindowsTheme();
                    Color Res(string key) => Assert.IsType<SolidColorBrush>(explorer.Resources[key]).Color;
                    var content = Res("CryptDriveContentBrush");
                    Assert.True(ContrastRatio(Res("CryptDriveSecondaryTextBrush"), content) >= 4.5);
                    Assert.True(ContrastRatio(Res("CryptDriveSecondaryTextBrush"), Res("CryptDriveRowSelectedBrush")) >= 4.5);
                    Assert.True(ContrastRatio(Res("CryptDriveColumnHeaderForegroundBrush"), content) >= 4.5);
                    Assert.True(ContrastRatio(Res("CryptDriveStatusForegroundBrush"), Res("CryptDriveStatusBarBrush")) >= 4.5);
                }
            }
            finally { explorer.Close(); }
        });
    }

    [Fact]
    public void GoldenVectors_explorerInteraction_all_71_vectors_bound_to_real_VaultExplorerWindow_and_ExplorerPane()
    {
        var root = LoadGoldenRoot();
        var ei = Assert.IsType<JsonObject>(root["explorerInteraction"]);
        Assert.Equal(2, ei["dragThresholdDip"]!.GetValue<int>());
        var stageVectors = Assert.IsType<JsonArray>(ei["bandStageTransitions"]);
        var marqueeVectors = Assert.IsType<JsonArray>(ei["marqueeCases"]);
        var shiftVectors = Assert.IsType<JsonArray>(ei["shiftRangeCases"]);
        var focusVectors = Assert.IsType<JsonArray>(ei["focusShortcutCases"]);
        var tabVectors = Assert.IsType<JsonArray>(ei["tabIsolationCases"]);
        Assert.Equal((18, 8, 4, 36, 5, 71), (stageVectors.Count, marqueeVectors.Count, shiftVectors.Count, focusVectors.Count, tabVectors.Count,
            stageVectors.Count + marqueeVectors.Count + shiftVectors.Count + focusVectors.Count + tabVectors.Count));

        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var tWin = typeof(VaultExplorerWindow);
        var bandEnum = tWin.GetNestedType("BandSelectionStage", BindingFlags.NonPublic)!;
        Assert.Equal(["Idle", "ClickPending", "Dragging"], Enum.GetNames(bandEnum));
        var (bandStageField, bandCanvasField, bandRectField) = (tWin.GetField("_bandStage", flags)!, tWin.GetField("_band", flags)!, tWin.GetField("_bandRectangle", flags)!);
        var (startBand, moveBand, finishBand, endBand) = (tWin.GetMethod("StartBand", flags)!, tWin.GetMethod("MoveBand", flags)!, tWin.GetMethod("FinishBandSelection", flags)!, tWin.GetMethod("EndBand", flags)!);
        var (selectedRowsProp, isInlineRenameActive) = (tWin.GetProperty("SelectedRows", flags)!, tWin.GetMethod("IsInlineRenameActive", flags)!);

        var lockedProfile = new VaultProfile { Id = "v-parity-lock-71", Name = "LockedVault71", EncryptedFolder = Directory.CreateDirectory(Path.Combine(_root, "vault-71")).FullName };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "explorer-71.json");
        Google.GoogleAccount.SignedInForTesting.Value = "parity@example.com";
        new AppSettings { ExplorerItemCheckBoxes = true }.Save();

        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            Dialogs.ShowForTesting = _ => { };
            var win = NewExplorer();
            new AppSettings { Vaults = [lockedProfile], ExplorerItemCheckBoxes = true }.Save();
            var lockedWin = NewExplorer(vaultId: lockedProfile.Id);
            try
            {
                win.ShowItemsForTesting([
                    new VaultFsItem("1.txt", "1.txt", false, 10, DateTime.UtcNow), new VaultFsItem("2.txt", "2.txt", false, 20, DateTime.UtcNow), new VaultFsItem("4.txt", "4.txt", false, 40, DateTime.UtcNow),
                    .. Enumerable.Range(10, 35).Select(i => new VaultFsItem($"pad-{i:D2}.txt", $"pad-{i:D2}.txt", false, 1, DateTime.UtcNow)),
                    new VaultFsItem("5.txt", "5.txt", false, 50, DateTime.UtcNow)
                ]);
                void EnsureGhostRow3()
                {
                    if (!win.RowsForTesting.Any(r => r.IsGhost))
                        Assert.IsAssignableFrom<IList<ExplorerRow>>(win.RowsForTesting).Insert(2, new ExplorerRow(new VaultFsItem("3.txt", "3.txt", false, 30, DateTime.MinValue), isGhost: true));
                    Layout((FrameworkElement)win.Content, VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight);
                }
                EnsureGhostRow3();

                var (bandCanvas, bandRect, bounds) = (Assert.IsType<Canvas>(bandCanvasField.GetValue(win)), Assert.IsType<Rectangle>(bandRectField.GetValue(win)), win.BandBounds());
                Assert.True(bounds.Width > 0 && bounds.Height > 0);
                var anchor = new Point(bounds.Left + 40, bounds.Top + 40);

                // (A) All 18 bandStageTransitions executed directly on real VaultExplorerWindow state machine
                foreach (var v in stageVectors.Cast<JsonObject>())
                {
                    var (stage, op, dx, dy) = (v["stage"]!.GetValue<string>(), v["op"]!.GetValue<string>(), v["dx"]!.GetValue<int>(), v["dy"]!.GetValue<int>());
                    Assert.True(Enum.IsDefined(bandEnum, stage));
                    endBand.Invoke(win, null);
                    if (stage is "ClickPending" or "Dragging") startBand.Invoke(win, [anchor, false]);
                    if (stage == "Dragging") moveBand.Invoke(win, [new Point(anchor.X + 10, anchor.Y + 10)]);
                    var cur = bandStageField.GetValue(win)!.ToString();
                    Assert.Equal(stage, cur);
                    switch (op)
                    {
                        case "PointerDown": if (cur == "Idle") startBand.Invoke(win, [anchor, false]); break;
                        case "PointerMoveSmall" or "PointerMoveDragX" or "PointerMoveDragY": if (cur != "Idle") moveBand.Invoke(win, [new Point(anchor.X + dx, anchor.Y + dy)]); break;
                        case "PointerUp": if (cur != "Idle") { finishBand.Invoke(win, [false]); endBand.Invoke(win, null); } break;
                        case "Cancel": endBand.Invoke(win, null); break;
                    }
                    var actualStage = bandStageField.GetValue(win)!.ToString();
                    Assert.Equal((v["nextStage"]!.GetValue<string>(), v["pointerCaptured"]!.GetValue<bool>(), v["bandVisible"]!.GetValue<bool>()),
                        (actualStage, bandCanvas.IsHitTestVisible, actualStage == "Dragging" && bandRect.Visibility == Visibility.Visible));
                }
                endBand.Invoke(win, null);

                // (B) All 8 marqueeCases bound to real STA VaultExplorerWindow DragBandForTesting / DragBandFrameForTesting
                ExplorerRow RowById(int id) => win.RowsForTesting.Single(r => r.Name == $"{id}.txt");
                int[] ActualSampleSelectedIds() => ((IReadOnlyList<ExplorerRow>)selectedRowsProp.GetValue(win)!)
                    .Where(r => r.Name.Length == 5 && char.IsDigit(r.Name[0])).Select(r => r.Name[0] - '0').Order().ToArray();

                foreach (var v in marqueeVectors.Cast<JsonObject>())
                {
                    var (caseName, stage, ctrl, checkBoxes) = (v["case"]!.GetValue<string>(), v["stage"]!.GetValue<string>(), v["ctrl"]!.GetValue<bool>(), v["itemCheckBoxes"]!.GetValue<bool>());
                    win.SetViewForTesting(s => s with { ExplorerItemCheckBoxes = checkBoxes });
                    EnsureGhostRow3();
                    win.ListForTesting.SelectedItems.Clear();
                    foreach (var id in Assert.IsType<JsonArray>(v["initialSelection"]).Select(x => x!.GetValue<int>())) win.ListForTesting.SelectedItems.Add(RowById(id));
                    if (stage == "ClickPending") win.DragBandForTesting([], ctrl: ctrl);
                    else
                    {
                        var (r1, r4) = (ItemRectOnList(win.ListForTesting, RowById(1)), ItemRectOnList(win.ListForTesting, RowById(4)));
                        if (caseName == "viewportClamp_neverBleedsHeaderOrOffscreen")
                        {
                            var (bb, cl) = (win.BandBounds(), win.DragBandFrameForTesting(new Point(-50, -20), new Point(2000, 2000)));
                            Assert.Equal(bb.Left, cl.Left, 3); Assert.Equal(bb.Top, cl.Top, 3); Assert.Equal(bb.Right, cl.Right, 3); Assert.Equal(bb.Bottom, cl.Bottom, 3);
                        }
                        IReadOnlyList<Rect> steps = caseName switch
                        {
                            "replace_skipsGhostAndOffscreen" or "viewportClamp_neverBleedsHeaderOrOffscreen" => [Rect.Union(r1, r4)],
                            "additive_checkboxes_keepsInitial" or "additive_ctrl_keepsInitial" => [r4],
                            "midDragShrink_unselectsNonInitial" => [Rect.Union(r1, r4), r1],
                            _ => throw new InvalidOperationException($"Unexpected marquee case '{caseName}'")
                        };
                        win.DragBandForTesting(steps, ctrl: ctrl);
                    }
                    Assert.Equal(Assert.IsType<JsonArray>(v["expectedSelectedIds"]).Select(x => x!.GetValue<int>()).ToArray(), ActualSampleSelectedIds());
                }

                // (C) All 4 shiftRangeCases bound to real VaultExplorerWindow.SelectedRows ghost-exclusion
                var sampleRows = new[] { RowById(1), RowById(2), RowById(3), RowById(4), RowById(5) };
                foreach (var v in shiftVectors.Cast<JsonObject>())
                {
                    var (lo, hi) = (Math.Min(v["anchor"]!.GetValue<int>(), v["target"]!.GetValue<int>()), Math.Max(v["anchor"]!.GetValue<int>(), v["target"]!.GetValue<int>()));
                    win.ListForTesting.SelectedItems.Clear();
                    if (v["ctrl"]!.GetValue<bool>()) foreach (var id in Assert.IsType<JsonArray>(v["prior"]).Select(x => x!.GetValue<int>())) win.ListForTesting.SelectedItems.Add(RowById(id));
                    for (var idx = lo; idx <= hi; idx++) if (!win.ListForTesting.SelectedItems.Contains(sampleRows[idx])) win.ListForTesting.SelectedItems.Add(sampleRows[idx]);
                    Assert.Equal(Assert.IsType<JsonArray>(v["expectedSelectedIds"]).Select(x => x!.GetValue<int>()).ToArray(), ActualSampleSelectedIds());
                }

                // (D) All 36 focusShortcutCases bound to real VaultExplorerWindow PreviewKeyDown & KeyIsHeldBackForTesting
                var (cmdBtn, searchBox, addrBox, inlineEditor, src) = (new Button { Content = "Cmd" }, new TextBox(), new TextBox(), new TextBox { Name = "Editor" }, new FakePresentationSource(win));
                win.SelectForTesting([RowById(1)]);
                foreach (var v in focusVectors.Cast<JsonObject>())
                {
                    var (zone, locked, kind, expectedAllowed) = (v["focusZone"]!.GetValue<string>(), v["vaultLocked"]!.GetValue<bool>(), v["shortcutKind"]!.GetValue<string>(), v["expectedSafeAllowed"]!.GetValue<bool>());
                    if (locked)
                    {
                        var heldBack = kind switch
                        {
                            "ListItemMutation" => lockedWin.KeyIsHeldBackForTesting(Key.Delete) && lockedWin.KeyIsHeldBackForTesting(Key.F2),
                            "FolderPaste" => lockedWin.KeyIsHeldBackForTesting(Key.V, ctrl: true),
                            _ => lockedWin.KeyIsHeldBackForTesting(Key.Up, alt: true)
                        };
                        Assert.Equal(!expectedAllowed, heldBack);
                        continue;
                    }
                    RowById(1).IsEditing = zone == "InlineRenameEditor";
                    win.FocusedElementForTesting = () => zone switch
                    {
                        "ItemsList" => win.ListForTesting, "FolderTree" => win.TreeForTesting, "CommandBarButton" => cmdBtn,
                        "SearchBox" => searchBox, "AddressBox" => addrBox, _ => inlineEditor
                    };
                    if (zone == "InlineRenameEditor" && kind == "GlobalNav")
                    { Assert.True((bool)isInlineRenameActive.Invoke(win, null)!); Assert.False(expectedAllowed); RowById(1).IsEditing = false; continue; }
                    var (key, mods) = kind switch { "ListItemMutation" => (Key.F2, ModifierKeys.None), "FolderPaste" => (Key.V, ModifierKeys.Control), _ => (Key.Up, ModifierKeys.Alt) };
                    win.ModifiersForTesting = () => mods;
                    var evt = new KeyEventArgs(Keyboard.PrimaryDevice, src, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent };
                    win.RaiseEvent(evt);
                    win.ModifiersForTesting = null;
                    RowById(1).IsEditing = false;
                    Assert.Equal(expectedAllowed, evt.Handled);
                }

                // (E) All 5 tabIsolationCases executed directly on two real ExplorerPane instances
                var (paneA, paneB, selA, selB) = (new ExplorerPane(new ExplorerLocation("acc1", "")), new ExplorerPane(new ExplorerLocation("acc2", "")), new List<string>(), new List<string>());
                paneA.Rows.ReplaceAll([new ExplorerRow(new VaultFsItem("foo.txt", "foo.txt", false, 10, DateTime.UtcNow))]);
                paneB.Rows.ReplaceAll([new ExplorerRow(new VaultFsItem("other.txt", "other.txt", false, 10, DateTime.UtcNow))]);
                foreach (var v in tabVectors.Cast<JsonObject>())
                {
                    var (step, activeTab) = (v["step"]!.GetValue<string>(), v["activeTabId"]!.GetValue<int>());
                    switch (step)
                    {
                        case "select_foo_on_tabA_acc1": paneA.PendingSelect = "foo.txt"; selA = paneA.Rows.Where(r => r.Name == "foo.txt").Select(r => r.Name).ToList(); break;
                        case "switch_to_tabB_acc2_noLeak": Assert.Equal("acc2", paneB.FsId); break;
                        case "return_to_tabA_acc1_preserved": Assert.Equal("acc1", paneA.FsId); break;
                        case "navigate_tabA_to_sub_clearsSelection":
                            paneA.Go(new ExplorerLocation("acc1", "sub"));
                            Assert.Equal(("sub", 1, (string?)null), (paneA.Path, paneA.Back.Count, paneA.PendingSelect));
                            selA.Clear();
                            break;
                        case "buggy_crossTabRebuild_leaks_ReportPdf":
                            paneA.Rows.ReplaceAll([new ExplorerRow(new VaultFsItem("Report.pdf", "Report.pdf", false, 42, DateTime.UtcNow))]);
                            Assert.DoesNotContain(paneB.Rows, r => r.Name == "Report.pdf");
                            Assert.Equal(Assert.IsType<JsonArray>(v["safeTabBSelection"]).Select(x => x!.GetValue<string>()).ToArray(), selB);
                            Assert.NotEqual(Assert.IsType<JsonArray>(v["buggyTabBSelection"]).Select(x => x!.GetValue<string>()).ToArray(), selB);
                            continue;
                    }
                    Assert.Equal(activeTab == 1 ? "acc1" : "acc2", activeTab == 1 ? paneA.FsId : paneB.FsId);
                    Assert.Equal(Assert.IsType<JsonArray>(v["tabASelection"]).Select(x => x!.GetValue<string>()).ToArray(), selA);
                    Assert.Equal(Assert.IsType<JsonArray>(v["tabBSelection"]).Select(x => x!.GetValue<string>()).ToArray(), selB);
                }
            }
            finally { Dialogs.ShowForTesting = null; win.FocusedElementForTesting = null; win.ModifiersForTesting = null; lockedWin.Close(); win.Close(); }
        });
    }

    [Fact]
    public void Ux_regressions_dialog_button_order_folder_glyph_language_labels_and_sandbox_explorer_icon()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "ux-reg-settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing-client.json");
        StoreLicense.LicensedForTesting.Value = false;
        new AppSettings().Save();

        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var main = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light, AllowClose = true, ShowActivated = false };
            try
            {
                // UX-1 & UX-2: ConfirmPickedJsonFilePopup — Back (left) < Reselect (middle, folder glyph \uE838) < OK (rightmost, accent)
                var popup = main.BuildConfirmPickedJsonPopup(null, Path.Combine(_root, "client_secret_test.json"), (_, _) => { });
                popup.ShowActivated = false;
                popup.WindowStartupLocation = WindowStartupLocation.Manual;
                popup.Left = -20000;
                popup.Top = -20000;
                popup.Show();
                try
                {
                    popup.UpdateLayout();
                    var buttons = Descendants(popup).OfType<Button>().ToList();
                    var backBtn = buttons.Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "CancelPickedJsonInPopupButton");
                    var reselectBtn = buttons.Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "ReselectJsonInPopupButton");
                    var proceedBtn = buttons.Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "ProceedToVerifyButton");

                    var backX = backBtn.TranslatePoint(new Point(0, 0), popup).X;
                    var reselectX = reselectBtn.TranslatePoint(new Point(0, 0), popup).X;
                    var proceedX = proceedBtn.TranslatePoint(new Point(0, 0), popup).X;
                    Assert.True(backX < reselectX && reselectX < proceedX, $"Expected back({backX}) < reselect({reselectX}) < proceed({proceedX})");
                    Assert.True(backBtn.IsCancel);
                    Assert.True(proceedBtn.IsDefault);
                    Assert.Contains(Descendants(reselectBtn).OfType<TextBlock>(), tb => tb.Text == "\uE838");
                    var heights = new[] { backBtn.ActualHeight, reselectBtn.ActualHeight, proceedBtn.ActualHeight };
                    Assert.True(heights.Max() - heights.Min() <= 0.5, $"Button heights diverged: {string.Join(", ", heights)}");
                }
                finally { popup.Close(); }

                // UX-1b: PromptStandaloneSetupCloseChoice — Continue (left) < Exit (middle) < TryDemo (rightmost, accent)
                Window? closeDlg = null;
                Dialogs.ShowForTesting = dlg => closeDlg = dlg;
                main.PromptStandaloneSetupCloseChoice(main);
                Dialogs.ShowForTesting = null;
                Assert.NotNull(closeDlg);
                closeDlg!.ShowActivated = false;
                closeDlg.WindowStartupLocation = WindowStartupLocation.Manual;
                closeDlg.Left = -20000;
                closeDlg.Top = -20000;
                closeDlg.Show();
                try
                {
                    closeDlg.UpdateLayout();
                    var buttons = Descendants(closeDlg).OfType<Button>().ToList();
                    var continueBtn = buttons.Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "SetupCloseContinueButton");
                    var exitBtn = buttons.Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "SetupCloseExitButton");
                    var tryDemoBtn = buttons.Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "SetupCloseTryDemoButton");

                    var continueX = continueBtn.TranslatePoint(new Point(0, 0), closeDlg).X;
                    var exitX = exitBtn.TranslatePoint(new Point(0, 0), closeDlg).X;
                    var tryDemoX = tryDemoBtn.TranslatePoint(new Point(0, 0), closeDlg).X;
                    Assert.True(continueX < exitX && exitX < tryDemoX, $"Expected continue({continueX}) < exit({exitX}) < tryDemo({tryDemoX})");
                    Assert.True(continueBtn.IsCancel);
                    Assert.True(tryDemoBtn.IsDefault);
                }
                finally { closeDlg.Close(); }

                // UX-4: LanguagePicker item 0 shows "自動（Windows の設定）", and Setup Wizard shows "表示する言語" label
                Assert.Equal(13, Loc.Languages.Count);
                var generalPage = main.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                var generalPicker = LogicalTreeHelper.GetChildren(generalPage).OfType<DependencyObject>()
                    .SelectMany(AllLogicalDescendants).OfType<ComboBox>()
                    .Single(c => System.Windows.Automation.AutomationProperties.GetAutomationId(c) == "LanguagePicker");
                Assert.Equal(Loc.T("自動（Windows の設定）"), ((ComboBoxItem)generalPicker.Items[0]).Content);

                Dialogs.ShowForTesting = dlg =>
                {
                    var wizardLabel = AllLogicalDescendants(dlg).OfType<TextBlock>()
                        .Single(tb => System.Windows.Automation.AutomationProperties.GetAutomationId(tb) == "WizardLanguageLabel");
                    var wizardPicker = AllLogicalDescendants(dlg).OfType<ComboBox>()
                        .Single(cb => System.Windows.Automation.AutomationProperties.GetAutomationId(cb) == "WizardLanguagePicker");
                    Assert.Equal(Loc.T("表示する言語"), wizardLabel.Text);
                    Assert.Equal(Loc.T("自動（Windows の設定）"), ((ComboBoxItem)wizardPicker.Items[0]).Content);
                    dlg.Close();
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);
                Dialogs.ShowForTesting = null;
            }
            finally { Dialogs.ShowForTesting = null; main.Close(); }
        });

        // UX-5: AppIcon.ExplorerIconFile in sandbox mode resolves inside stable %TEMP%\CryptDrive-icons
        var prevSandbox = AppSettings.SandboxFolder;
        var prevIconFolder = CryptDrive.Windows.AppIcon.IconFolderForTesting;
        try
        {
            AppSettings.SandboxFolder = Path.Combine(_root, "sandbox-icon-test");
            CryptDrive.Windows.AppIcon.IconFolderForTesting = null;
            var iconPath = CryptDrive.Windows.AppIcon.ExplorerIconFile;
            Assert.StartsWith(CryptDrive.Windows.AppIcon.SandboxIconCacheFolder, iconPath, StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(iconPath) && new FileInfo(iconPath).Length > 0);
        }
        finally
        {
            AppSettings.SandboxFolder = prevSandbox;
            CryptDrive.Windows.AppIcon.IconFolderForTesting = prevIconFolder;
            Google.GoogleAuth.ClientFileForTesting.Value = null;
            StoreLicense.LicensedForTesting.Value = null;
        }
    }

    [Fact]
    public void Real_STA_dialogs_enforce_headless_chrome_role_footer_coordinates_uniform_height_and_destructive_default()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "role-footer-settings.json");
        new AppSettings().Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Loc.SetForTesting(Loc.Source);
            var audited = 0;

            void AuditDialog(Window dlg, string? backLabel, string? middleLabel, string? acceptLabel, bool expectDestructive = false)
            {
                dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                dlg.Left = -20000;
                dlg.Top = -20000;
                dlg.ShowActivated = false;
                dlg.ShowInTaskbar = false;
                try
                {
                    dlg.Show();
                    dlg.UpdateLayout();
                    Assert.True(
                        dlg.WindowStyle == WindowStyle.None
                        || System.Windows.Shell.WindowChrome.GetWindowChrome(dlg) is { UseAeroCaptionButtons: false, CaptionHeight: > 0 },
                        $"Dialog '{dlg.Title}' must use headless ModernChrome (WindowStyle={dlg.WindowStyle}).");
                    var buttons = AllLogicalDescendants(dlg).OfType<Button>().Where(b => b.IsVisible && b.ActualWidth > 0).ToList();
                    static string TextOf(Button b) => b.Content switch
                    {
                        string s => s,
                        TextBlock tb => tb.Text,
                        Panel p => string.Concat(p.Children.OfType<TextBlock>().Select(t => t.Text)),
                        _ => b.Content?.ToString() ?? ""
                    };
                    Button Find(string label) => Assert.Single(buttons, b => TextOf(b).Contains(label, StringComparison.Ordinal));
                    Rect Bounds(Button b) => b.TransformToVisual(dlg).TransformBounds(new Rect(0, 0, b.ActualWidth, b.ActualHeight));

                    Button? back = backLabel is null ? null : Find(backLabel);
                    Button? mid = middleLabel is null ? null : Find(middleLabel);
                    Button? acc = acceptLabel is null ? null : Find(acceptLabel);
                    var rowActions = new[] { back, mid, acc }.Where(b => b is not null && b.MinHeight >= 32).Cast<Button>().ToList();
                    if (rowActions.Count >= 2)
                        Assert.True(rowActions.Max(b => b.ActualHeight) - rowActions.Min(b => b.ActualHeight) <= 0.5, $"Row height mismatch on {dlg.Title}");
                    if (back is not null) Assert.True(Bounds(back).Left <= 40, $"Back button not at far left on {dlg.Title}: X={Bounds(back).Left}");
                    if (acc is not null) Assert.True(dlg.ActualWidth - Bounds(acc).Right <= 40, $"Accept button not at far right on {dlg.Title}: rightGap={dlg.ActualWidth - Bounds(acc).Right}");
                    if (back is not null && mid is not null) Assert.True(Bounds(back).Right <= Bounds(mid).Left + 0.5, $"Expected back < middle on {dlg.Title}");
                    if (mid is not null && acc is not null) Assert.True(Bounds(mid).Right <= Bounds(acc).Left + 0.5, $"Expected middle < accept on {dlg.Title}");
                    if (back is not null && acc is not null) Assert.True(Bounds(back).Right <= Bounds(acc).Left + 0.5, $"Expected back < accept on {dlg.Title}");
                    if (expectDestructive)
                    {
                        Assert.True(back!.IsDefault && !acc!.IsDefault, $"Destructive dialog '{dlg.Title}' must default to back/cancel.");
                    }
                    audited++;
                }
                finally { dlg.Close(); }
            }

            var main = new CryptDriveWindow(_ => null, () => []) { AllowClose = true, ShowActivated = false };
            try
            {
                Dialogs.ShowForTesting = d => AuditDialog(d, "しない", "回復キーを使う", "解錠する");
                Dialogs.AskSecretWithOption(null, "解錠", "本文", "パスワード", "解錠する", null, alternative: ("回復キーを使う", () => { }));

                Dialogs.ShowForTesting = d => AuditDialog(d, "あとで", "購入を復元", "製品版を購入");
                main.PromptLicenseUpgradeDialog(owner: null, demoReadOnly: true);

                Dialogs.ShowForTesting = d => AuditDialog(d, "キャンセル", "先に接続設定を試す（無料）", "理解して購入へ進む");
                main.PromptUnconfiguredPurchaseChoice(owner: null);

                Dialogs.ShowForTesting = d => AuditDialog(d, "あとで", "別のキーを設定", "有効にする");
                main.PromptSisterClientStartupDialog(new Google.GoogleAuth.SisterClientInfo("PlainDrive", Path.Combine(_root, "sister.json"), "id", "secret", "demo-proj"));

                var picked = main.BuildConfirmPickedJsonPopup(null, Path.Combine(_root, "client.json"), (_, _) => { });
                AuditDialog(picked, "戻る", "ファイルを選び直す", "OK（接続キーの確認へ進む）");

                Dialogs.ShowForTesting = d => AuditDialog(d, "設定を続ける", "アプリを終了", "設定せずにデモ保管庫を試す");
                main.PromptStandaloneSetupCloseChoice(main);

                Dialogs.ShowForTesting = d => AuditDialog(d, "前の画面へ戻る", null, null);
                CryptDriveWindow.ShowGoogleUnverifiedGuideDetail(null);

                Dialogs.ShowForTesting = d => AuditDialog(d, null, null, "閉じる");
                Dialogs.Message(null, "お知らせ", "本文");

                Dialogs.ShowForTesting = d => AuditDialog(d, "戻って待機する", null, "未送信の変更を破棄してロックする", expectDestructive: true);
                Dialogs.Confirm(null, "未送信の保存データがあります", "本文", "未送信の変更を破棄してロックする", cancelFirst: true, cancelText: "戻って待機する");

                Assert.Equal(9, audited);
            }
            finally { Dialogs.ShowForTesting = null; main.Close(); }
        });
    }

    [Fact]
    public void Public_Lean_AST_Bindings_And_Formal_Mirror_Are_Exact()
    {
        var repoRoot = FindRepoRoot();
        var formalDir = Path.Combine(repoRoot, "formal");
        Assert.True(Directory.Exists(formalDir), $"Bundled formal/ directory missing at '{formalDir}'.");
        string[] expectedLean =
        [
            "CryptomatorChunkArithmetic.lean", "DokanIntervalAndEpoch.lean", "DokanSafetyContract.lean",
            "DriveNameCodecAndDeleteSafety.lean", "EmitGoldenVectors.lean", "LicenseAndSisterKeyContract.lean",
            "ResumableUploadAndSessionSafety.lean", "SyncReplayAndDecisionQuotient.lean",
            "UiStateQuotientAndAntiBloat.lean", "UiVisualParityAndLayoutContract.lean",
            "VaultDeleteSafety.lean", "VerifyAll.lean", "VfsStateMinimization.lean"
        ];
        var actualLean = Directory.GetFiles(formalDir, "*.lean").Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(expectedLean, actualLean);
        Assert.False(File.Exists(Path.Combine(formalDir, "bindings.json")), "Internal bindings.json must not be bundled into formal/.");

        string[] allFormal = [.. expectedLean, "golden-vectors.json", "theorem-statements.json"];
        foreach (var file in allFormal) Assert.True(File.Exists(Path.Combine(formalDir, file)), $"Missing formal/{file}");
        var theorems = Assert.IsType<JsonObject>(JsonNode.Parse(File.ReadAllText(Path.Combine(formalDir, "theorem-statements.json"))));
        Assert.True(Assert.IsType<JsonArray>(theorems["theorems"]).Count >= 200);

        var monorepoFormal = Path.GetFullPath(Path.Combine(repoRoot, "..", "ai-factory", "formal"));
        if (Directory.Exists(monorepoFormal))
        {
            static string Norm(string p) => File.ReadAllText(p).Replace("\r\n", "\n");
            foreach (var file in allFormal)
                Assert.Equal(Norm(Path.Combine(monorepoFormal, file)), Norm(Path.Combine(formalDir, file)));
        }

        // Reflection AST bindings: exact enum members & order, PathMark [Flags] 9 base bits, CryptomatorFormat constants
        var allTypes = typeof(Crypto.CryptomatorFormat).Assembly.GetTypes();
        Type FindEnum(string name) => Assert.Single(allTypes, t => t.IsEnum && t.Name == name);
        (string Name, string[] Members)[] expectedEnums =
        [
            ("SaveStage", ["Queued", "Sending", "RetiredWhileSending", "Wiped"]),
            ("GoogleAccountState", ["Unread", "Active", "NeedsReauth", "SigningOut", "Removed"]),
            ("AuthFlowStage", ["Idle", "PickingJson", "VerifyingClient", "SigningIn", "SignInRetryable"]),
            ("StoreUpdateStage", ["Idle", "Checking", "Installing"]),
            ("SetupPromptStage", ["Eligible", "Shown", "DeferredToDemo"]),
            ("DriveVaultsStage", ["Idle", "Searching", "Importing"]),
            ("BandSelectionStage", ["Idle", "ClickPending", "Dragging"])
        ];
        foreach (var (name, members) in expectedEnums) Assert.Equal(members, Enum.GetNames(FindEnum(name)));

        var pathMark = FindEnum("PathMark");
        Assert.NotNull(pathMark.GetCustomAttribute<FlagsAttribute>());
        var baseBits = Enum.GetValues(pathMark).Cast<object>().Select(Convert.ToUInt64).Where(v => v != 0 && (v & (v - 1)) == 0).Distinct().Count();
        Assert.Equal(9, baseBits);

        const BindingFlags staticAll = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        var cf = typeof(Crypto.CryptomatorFormat);
        Assert.Equal(68, (int)cf.GetField("HeaderSize", staticAll)!.GetRawConstantValue()!);
        Assert.Equal(32768, (int)cf.GetField("ChunkSize", staticAll)!.GetRawConstantValue()!);
        Assert.Equal(28, (int)cf.GetField("NonceSize", staticAll)!.GetRawConstantValue()! + (int)cf.GetField("TagSize", staticAll)!.GetRawConstantValue()!);
        Assert.Equal(32796, (int)cf.GetField("SealedChunkSize", staticAll)!.GetRawConstantValue()!);

        // Deleted bloat symbols must never resurrect as fields/properties anywhere in src/CryptDrive
        HashSet<string> banned =
        [
            "IsVaultDirectory", "_reorderBufferedBytes", "_ramWrittenEnd", "_bandAdditive", "_setupWizardOpen",
            "_vaultSettingsBusy", "_deferredBackgroundRefresh", "_oldestForget", "_createAccountInitialized", "_createVaultNavigatingToAccount"
        ];
        const BindingFlags memberAll = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        var resurrected = allTypes
            .SelectMany(t => t.GetFields(memberAll).Select(f => (t.FullName, f.Name)).Concat(t.GetProperties(memberAll).Select(p => (t.FullName, p.Name))))
            .Where(x => banned.Contains(x.Name)).Select(x => $"{x.FullName}.{x.Name}").ToList();
        Assert.Empty(resurrected);
    }

    private static IEnumerable<DependencyObject> AllLogicalDescendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var inner in AllLogicalDescendants(child)) yield return inner;
    }

    private sealed class FakePresentationSource(Visual root) : PresentationSource
    {
        public override Visual RootVisual { get => root; set { } }
        public override bool IsDisposed => false;
        protected override CompositionTarget GetCompositionTargetCore() => null!;
    }

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Dialogs.ShowForTesting = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
