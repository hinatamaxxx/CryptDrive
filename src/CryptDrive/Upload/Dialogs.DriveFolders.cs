using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CryptDrive.Google;

namespace CryptDrive.Upload;

/// <summary>The Google Drive folders, as an installer's "参照…": where in My Drive a new vault is made.</summary>
internal static partial class Dialogs
{
    /// <summary>What the folder picker asks Google Drive (the tests give their own).</summary>
    internal sealed record DriveFolderSource(
        Func<CancellationToken, Task<DriveFolder>> MyDrive,
        Func<DriveFolder, CancellationToken, Task<IReadOnlyList<DriveFolder>>> Folders,
        Func<DriveFolder, string, CancellationToken, Task<DriveFolder>> Create)
    {
        /// <summary>The folders of <paramref name="account"/>'s Drive (案A: the account chosen for the new vault, never another's).</summary>
        public static DriveFolderSource For(GoogleAccountSession account) => new(
            token => GoogleDriveVaults.MyDriveAsync(account, token),
            (parent, token) => GoogleDriveVaults.FoldersAsync(account, parent, token),
            (parent, name, token) => GoogleDriveVaults.CreateFolderAsync(account, parent, name, token));
    }

    /// <summary>
    /// "作成場所の変更": the folders of My Drive in a tree, from "/My Drive" (マイドライブ) down, each folder's subfolders
    /// read when it is opened; "新しいフォルダー…" makes one in the folder selected. The folder chosen, or null when
    /// canceled. <paramref name="current"/> (a path such as "/My Drive/CryptDrive") is selected once it is listed.
    /// </summary>
    public static DriveFolder? PickDriveFolder(Window? owner, string current, DriveFolderSource source, string? currentId = null)
    {
        var window = BuildDriveFolderPicker(owner, current, source, out var chosen, currentId);
        Show(window);
        return chosen();
    }

    /// <summary>Reusable Drive folder tree + inline new-folder bar shared by the standalone dialog and Create Vault's in-popup subview.</summary>
    internal sealed class DriveFolderPickerView
    {
        public required StackPanel Content { get; init; }
        public required TreeView Tree { get; init; }
        public required TextBlock SelectedText { get; init; }
        public required Button NewFolderButton { get; init; }
        public required Func<DriveFolder?> SelectedFolder { get; init; }
        public required Func<bool> IsInlineNewFolderOpen { get; init; }
        public required Action CloseInlineNewFolder { get; init; }
        public required Func<Task> LoadAsync { get; init; }
        public required Action Cancel { get; init; }
    }

    /// <summary>
    /// Builds the lazy-loading Google Drive folder tree (<c>DriveFolders</c>), selection line (<c>DriveFolderSelected</c>),
    /// "新しいフォルダー…" trigger (<c>NewDriveFolder</c>), and inline new-folder bar (<c>InlineNewDriveFolderPanel</c>)
    /// without ever spawning a child <see cref="AskName"/> popup.
    /// </summary>
    internal static DriveFolderPickerView BuildDriveFolderPickerContent(
        string current,
        DriveFolderSource source,
        double treeHeight,
        Action<DriveFolder?>? onSelectionChanged = null,
        FrameworkElement? resourceHost = null, string? currentId = null)
    {
        var content = new StackPanel();
        var tree = new TreeView { Height = treeHeight, Margin = new Thickness(0, 0, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(tree, "DriveFolders");
        content.Children.Add(tree);

        var selected = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(selected, "DriveFolderSelected");
        content.Children.Add(selected);

        var create = Action(Loc.T("新しいフォルダー…"), resourceHost: resourceHost);
        create.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(create, "NewDriveFolder");

        // Inline new-folder bar (never spawns a child AskName popup)
        var inlineLabel = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6) };
        var inlineName = new TextBox { VerticalContentAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetAutomationId(inlineName, "InlineNewDriveFolderName");
        System.Windows.Automation.AutomationProperties.SetName(inlineName, Loc.T("新しいフォルダー"));
        var inlineCancel = new Button { Content = Stop, Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(inlineCancel, "CancelInlineNewDriveFolder");
        var inlineConfirm = new Button { Content = Loc.T("作成する"), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(6, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(inlineConfirm, "ConfirmInlineNewDriveFolder");
        var inlineInputRow = new Grid();
        inlineInputRow.ColumnDefinitions.Add(new ColumnDefinition());
        inlineInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inlineInputRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inlineInputRow.Children.Add(inlineName);
        Grid.SetColumn(inlineCancel, 1);
        inlineInputRow.Children.Add(inlineCancel);
        Grid.SetColumn(inlineConfirm, 2);
        inlineInputRow.Children.Add(inlineConfirm);
        var inlineError = new TextBlock { Foreground = Brushes.IndianRed, FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(inlineError, "InlineNewDriveFolderError");
        var inlineStack = new StackPanel();
        inlineStack.Children.Add(inlineLabel);
        inlineStack.Children.Add(inlineInputRow);
        inlineStack.Children.Add(inlineError);
        var inlinePanel = new Border
        {
            Child = inlineStack,
            Padding = new Thickness(12, 10, 12, 10),
            Margin = new Thickness(0, 2, 0, 8),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Visibility = Visibility.Collapsed
        };
        inlinePanel.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        inlinePanel.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(inlinePanel, "InlineNewDriveFolderPanel");
        content.Children.Add(inlinePanel);

        var problem = new TextBlock { Foreground = Brushes.IndianRed, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 4) };
        content.Children.Add(problem);

        var closing = new CancellationTokenSource();
        var creating = false;
        TreeViewItem? inlineParentItem = null;
        DriveFolder? inlineParent = null;

        void Fail(Exception error)
        {
            if (error is OperationCanceledException && closing.IsCancellationRequested) return;
            problem.Text = Loc.F("Google ドライブのフォルダーを読めませんでした：{0}", error.Message);
            problem.Visibility = Visibility.Visible;
        }
        TreeViewItem Item(DriveFolder folder, string? label = null)
        {
            var name = label ?? folder.Path[(folder.Path.LastIndexOf('/') + 1)..];
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock { Text = "", FontFamily = CryptDriveWindow.IconFont, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            header.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var item = new TreeViewItem { Header = header, Tag = folder };
            System.Windows.Automation.AutomationProperties.SetName(item, name);
            // (a folder's subfolders are read when it is opened: until then one empty line stands for them)
            item.Items.Add(new TreeViewItem { Header = Loc.T("読み込んでいます…"), IsEnabled = false });
            item.Expanded += async (_, e) =>
            {
                if (!ReferenceEquals(e.OriginalSource, item) || item.Items is not [TreeViewItem { IsEnabled: false }]) return;
                await FillAsync(item);
            };
            return item;
        }
        // True when the folder's subfolders were read; otherwise it is left closed with its line "読み込んでいます…", to open again.
        async Task<bool> FillAsync(TreeViewItem item, string? select = null)
        {
            try
            {
                var children = await source.Folders((DriveFolder)item.Tag, closing.Token);
                item.Items.Clear();
                foreach (var child in children)
                {
                    var node = Item(child);
                    item.Items.Add(node);
                    if (select is not null && child.Id == select) node.IsSelected = true;
                }
                problem.Visibility = Visibility.Collapsed;
                return true;
            }
            catch (Exception error)
            {
                item.Items.Clear();
                item.Items.Add(new TreeViewItem { Header = Loc.T("読み込んでいます…"), IsEnabled = false });
                item.IsExpanded = false;
                Fail(error);
                return false;
            }
        }
        DriveFolder? Selected() => (tree.SelectedItem as TreeViewItem)?.Tag as DriveFolder;

        void UpdateInlineConfirm()
        {
            var typed = inlineName.Text.Trim();
            var wrong = typed.Length == 0 ? null : VaultCatalog.NameProblem(typed);
            var ready = !creating && typed.Length > 0 && wrong is null;
            inlineConfirm.IsEnabled = ready;
            if (ready && (resourceHost?.TryFindResource("AccentButtonStyle") ?? inlineConfirm.TryFindResource("AccentButtonStyle") ?? Application.Current?.TryFindResource("AccentButtonStyle")) is Style accent)
                inlineConfirm.Style = accent;
            else
                inlineConfirm.ClearValue(FrameworkElement.StyleProperty);
            inlineError.Text = wrong ?? "";
            inlineError.Visibility = wrong is null ? Visibility.Collapsed : Visibility.Visible;
        }

        void CloseInline()
        {
            if (creating) return;
            inlinePanel.Visibility = Visibility.Collapsed;
            inlineParentItem = null;
            inlineParent = null;
            inlineError.Text = "";
            inlineError.Visibility = Visibility.Collapsed;
            create.IsEnabled = Selected() is not null;
        }

        void Update()
        {
            var folder = Selected();
            create.IsEnabled = !creating && inlinePanel.Visibility != Visibility.Visible && folder is not null;
            selected.Text = folder is null ? "" : Loc.F("選択中：{0}", folder.Path);
            onSelectionChanged?.Invoke(creating ? null : folder);
        }

        tree.SelectedItemChanged += (_, _) =>
        {
            if (inlinePanel.Visibility == Visibility.Visible && !creating && !ReferenceEquals(tree.SelectedItem, inlineParentItem))
                CloseInline();
            Update();
        };

        create.Click += (_, _) =>
        {
            if (creating || tree.SelectedItem is not TreeViewItem { Tag: DriveFolder parent } item) return;
            inlineParentItem = item;
            inlineParent = parent;
            inlineLabel.Text = Loc.F("「{0}」の中に作るフォルダーの名前", parent.Path);
            inlineName.Text = Loc.T("新しいフォルダー");
            inlineError.Text = "";
            inlineError.Visibility = Visibility.Collapsed;
            inlinePanel.Visibility = Visibility.Visible;
            create.IsEnabled = false;
            UpdateInlineConfirm();
            inlineName.Focus();
            inlineName.SelectAll();
        };

        inlineName.TextChanged += (_, _) => UpdateInlineConfirm();
        inlineCancel.Click += (_, _) => CloseInline();

        async Task CommitInlineCreateAsync()
        {
            if (creating || inlineParent is not { } parent || inlineParentItem is not { } item) return;
            var typed = inlineName.Text.Trim();
            if (typed.Length == 0) return;
            if (VaultCatalog.NameProblem(typed) is { } wrong)
            {
                inlineError.Text = wrong;
                inlineError.Visibility = Visibility.Visible;
                inlineName.Focus();
                inlineName.SelectAll();
                return;
            }
            creating = true;
            Update();
            inlineName.IsEnabled = inlineCancel.IsEnabled = inlineConfirm.IsEnabled = create.IsEnabled = false;
            try
            {
                var made = await source.Create(parent, typed, closing.Token);
                inlinePanel.Visibility = Visibility.Collapsed;
                inlineParentItem = null;
                inlineParent = null;
                if (await FillAsync(item, made.Id)) item.IsExpanded = true;
            }
            catch (Exception error)
            {
                if (!(error is OperationCanceledException && closing.IsCancellationRequested))
                {
                    inlineError.Text = error.Message;
                    inlineError.Visibility = Visibility.Visible;
                }
            }
            finally
            {
                creating = false;
                inlineName.IsEnabled = inlineCancel.IsEnabled = true;
                if (inlinePanel.Visibility == Visibility.Visible) UpdateInlineConfirm();
                Update();
            }
        }

        inlineConfirm.Click += (_, _) => _ = CommitInlineCreateAsync();
        inlineName.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape)
            {
                e.Handled = true;
                CloseInline();
            }
            else if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                if (inlineConfirm.IsEnabled) _ = CommitInlineCreateAsync();
            }
        };

        async Task LoadAsync()
        {
            Update();
            try
            {
                var top = Item(await source.MyDrive(closing.Token), Loc.T("マイドライブ"));
                tree.Items.Add(top);
                top.IsSelected = true;
                await RestoreAsync(top);

                async Task<bool> RestoreAsync(TreeViewItem parent)
                {
                    if (!await FillAsync(parent)) return false;
                    parent.IsExpanded = true;
                    var nodes = parent.Items.OfType<TreeViewItem>();
                    var match = nodes.FirstOrDefault(node => node.Tag is DriveFolder folder &&
                        (currentId is null ? folder.Path == current : folder.Id == currentId));
                    if (match is not null) { match.IsSelected = true; match.BringIntoView(); return true; }
                    foreach (var node in nodes)
                        if (node.Tag is DriveFolder folder && current.StartsWith(folder.Path + "/", StringComparison.Ordinal)
                            && await RestoreAsync(node)) return true;
                    if (parent != top) parent.IsExpanded = false;
                    return false;
                }
            }
            // (whatever went wrong is said in the dialog: an async handler's error would otherwise leave it half drawn, neon H-12)
            catch (Exception error) { Fail(error); }
        }

        return new DriveFolderPickerView
        {
            Content = content,
            Tree = tree,
            SelectedText = selected,
            NewFolderButton = create,
            SelectedFolder = Selected,
            IsInlineNewFolderOpen = () => inlinePanel.Visibility == Visibility.Visible,
            CloseInlineNewFolder = CloseInline,
            LoadAsync = LoadAsync,
            Cancel = () => closing.Cancel()
        };
    }

    /// <summary>The folder picker's window, not shown yet, and what it returns once closed (for the tests too).</summary>
    internal static Window BuildDriveFolderPicker(Window? owner, string current, DriveFolderSource source, out Func<DriveFolder?> chosen, string? currentId = null)
    {
        var window = Create(owner, Loc.T("Google ドライブの作成場所を選ぶ"), 520);
        var choose = Action(Loc.T("このフォルダーを選ぶ"), accent: true, resourceHost: window);
        choose.Margin = new Thickness(8, 0, 0, 0);
        var cancel = Action(Stop, resourceHost: window);
        cancel.Margin = new Thickness(0);
        cancel.IsCancel = true;

        var picker = BuildDriveFolderPickerContent(
            current,
            source,
            treeHeight: 280,
            onSelectionChanged: folder => choose.IsEnabled = folder is not null,
            resourceHost: window, currentId: currentId);

        // (gray "やめる" at the bottom left, gray "新しいフォルダー…" to the left of blue "このフォルダーを選ぶ" at the bottom right)
        var body = Content(window, Footer(aside: cancel, picker.NewFolderButton, choose));
        body.Children.Add(Heading(Loc.T("Google ドライブの作成場所を選ぶ")));
        body.Children.Add(Body(Loc.T("保管庫は、選んだフォルダーの中に保管庫名のフォルダーとして作成されます。")));
        body.Children.Add(picker.Content);

        DriveFolder? result = null;
        chosen = () => result;
        window.Closed += (_, _) => picker.Cancel();
        window.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && picker.IsInlineNewFolderOpen())
            {
                e.Handled = true;
                picker.CloseInlineNewFolder();
            }
        };
        window.Loaded += async (_, _) => await picker.LoadAsync();
        choose.IsDefault = true;
        choose.Click += (_, _) =>
        {
            if (!choose.IsEnabled || picker.SelectedFolder() is not { } folder) return;
            result = folder;
            window.Close();
        };
        cancel.Click += (_, _) => window.Close();
        return window;
    }
}
