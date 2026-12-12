using System.Drawing;

namespace DiscRenamer;

public class MainForm : Form
{
    // every control sizes itself to its text; panels below arrange them, so nothing can overlap at any display scaling
    readonly TextBox txtFolder = new() { Anchor = AnchorStyles.Left | AnchorStyles.Right };
    readonly Button btnBrowse = Btn("Folder...");
    readonly Button btnScan = Btn("Scan");
    readonly Button btnStop = Btn("Stop", false);
    readonly Button btnApply = Btn("Apply ticked rows", false);
    readonly Button btnUndo = Btn("Undo from log...");
    readonly Button btnSettings = Btn("Settings...");
    readonly CheckBox chkCovers = new() { Text = "Download missing covers", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    readonly CheckBox chkUpgrade = new() { Text = "Replace smaller existing covers (old ones kept in _replaced-covers)", AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    readonly CheckBox chkPicFolders = new() { Text = "Pictures without a video: rename and move into a folder of their own", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    readonly CheckBox chkAgm = new() { Text = "Mark releases you don't keep with \"AGm\" (labels in Settings)", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 12, 3) };
    readonly RadioButton radKeep = new() { Text = "Keep folders as they are", AutoSize = true, Margin = new Padding(3, 6, 6, 3) };
    readonly RadioButton radMerge = new() { Text = "Merge everything into the top folder and delete empty folders", Checked = true, AutoSize = true, Margin = new Padding(3, 6, 6, 3) };
    readonly DataGridView grid = new() { Dock = DockStyle.Fill, AllowUserToAddRows = false, RowHeadersVisible = false, SelectionMode = DataGridViewSelectionMode.CellSelect,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize, AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None };
    readonly PictureBox pic = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(40, 40, 40) };
    readonly Label picInfo = new() { Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(4) };
    readonly Button btnFindCover = new() { Text = "Show best cover for selected row", Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
    readonly Label status = new() { Dock = DockStyle.Fill, AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(0, 4, 0, 4) };
    readonly ProgressBar bar = new() { Anchor = AnchorStyles.Right, Style = ProgressBarStyle.Marquee, Visible = false };

    static Button Btn(string text, bool enabled = true) =>
        new() { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Enabled = enabled, Padding = new Padding(6, 2, 6, 2) };

    int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);   // scale a 100%-size pixel value to this screen

    // the app icon with all its sizes (16–256 px), so the taskbar and title bar get a sharp one
    static readonly Icon AppIcon = LoadIcon();
    static Icon LoadIcon()
    {
        try { using var s = typeof(MainForm).Assembly.GetManifestResourceStream("app.ico"); return s == null ? null : new Icon(s); }
        catch { return null; }
    }

    List<Row> rows;
    CancellationTokenSource cts;
    bool busyEdit;

    static readonly (string Name, int Width, bool Edit)[] Cols =
    {
        ("Apply", 46, true), ("Type", 48, false), ("Folder", 110, false), ("OldName", 240, false), ("Code", 85, true),
        ("Date", 72, true), ("English", 115, true), ("Japanese", 90, true), ("Res", 45, true), ("Suffix", 62, true),
        ("NewName", 330, false), ("Cover", 95, false), ("Genre", 140, false), ("Sources", 110, false), ("Note", 280, false)
    };

    public MainForm(string folder)
    {
        Text = "DiscRenamer " + typeof(MainForm).Assembly.GetName().Version.ToString(3);   // from <Version> in the .csproj
        Icon = AppIcon;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        var work = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(Math.Min(S(1400), work.Width - 40), Math.Min(S(820), work.Height - 40));
        MinimumSize = new Size(Math.Min(S(820), work.Width), Math.Min(S(480), work.Height));
        txtFolder.Text = folder;

        // root: toolbar (auto height) / table + preview (fills) / status line (auto height)
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(S(6)) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(root);

        // toolbar row 1: folder box stretches, buttons keep their natural size
        var row1 = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 8, RowCount = 1, Margin = Padding.Empty };
        row1.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 7; i++) row1.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        txtFolder.MinimumSize = new Size(S(200), 0);
        txtFolder.Margin = new Padding(3, 5, 3, 3);
        row1.Controls.Add(txtFolder, 0, 0);
        var buttons = new Control[] { btnBrowse, btnScan, btnStop, btnApply, btnUndo, btnSettings };
        for (int i = 0; i < buttons.Length; i++) row1.Controls.Add(buttons[i], i + 1, 0);

        // toolbar row 2: cover options; row 3: folder handling. Both wrap onto more lines when the window is narrow
        var row2 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty };
        row2.Controls.Add(new Label { Text = "Covers:", AutoSize = true, Margin = new Padding(3, 8, 6, 3), Font = new Font(Font, FontStyle.Bold) });
        row2.Controls.AddRange(new Control[] { chkCovers, chkUpgrade, chkPicFolders });
        var row3 = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty };
        row3.Controls.Add(new Label { Text = "Folders:", AutoSize = true, Margin = new Padding(3, 8, 6, 3), Font = new Font(Font, FontStyle.Bold) });
        row3.Controls.AddRange(new Control[] { radKeep, radMerge, chkAgm });

        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 0, 0, S(4)) };
        for (int i = 0; i < 3; i++) toolbar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        toolbar.Controls.Add(row1, 0, 0); toolbar.Controls.Add(row2, 0, 1); toolbar.Controls.Add(row3, 0, 2);
        root.Controls.Add(toolbar, 0, 0);

        // middle: table on the left, cover preview on the right
        var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel2, Margin = Padding.Empty };
        split.Panel1.Controls.Add(grid);
        var preview = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        preview.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        preview.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        preview.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        preview.Controls.Add(btnFindCover, 0, 0); preview.Controls.Add(pic, 0, 1); preview.Controls.Add(picInfo, 0, 2);
        split.Panel2.Controls.Add(preview);
        root.Controls.Add(split, 0, 1);
        Load += (_, _) =>
        {
            split.Panel2MinSize = S(220);
            split.SplitterDistance = Math.Max(S(300), split.Width - S(380));
            picInfo.MaximumSize = new Size(split.Panel2.Width - S(10), 0);
        };
        split.SplitterMoved += (_, _) => picInfo.MaximumSize = new Size(split.Panel2.Width - S(10), 0);

        // bottom: status text stretches, progress bar on the right
        var bottom = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); bottom.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.Size = new Size(S(160), S(16));
        bottom.Controls.Add(status, 0, 0); bottom.Controls.Add(bar, 1, 0);
        root.Controls.Add(bottom, 0, 2);
        status.Text = "Pick a folder and press Scan, or drag a folder onto this window. Nothing changes until you press Apply.";

        foreach (var c in Cols)
        {
            DataGridViewColumn col = c.Name == "Apply" ? new DataGridViewCheckBoxColumn() : new DataGridViewTextBoxColumn();
            col.Name = c.Name; col.HeaderText = c.Name; col.Width = S(c.Width); col.ReadOnly = !c.Edit;
            grid.Columns.Add(col);
        }
        grid.RowTemplate.Height = S(24);

        // "select all" checkbox drawn in the Apply column header; clicking the header ticks/unticks every row with a code
        grid.Columns["Apply"].HeaderText = "";
        grid.Columns["Apply"].SortMode = DataGridViewColumnSortMode.NotSortable;
        grid.CellPainting += (_, e) =>
        {
            if (e.RowIndex != -1 || e.ColumnIndex != 0) return;
            e.PaintBackground(e.CellBounds, false);
            var state = AllTicked() ? System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal
                      : AnyTicked() ? System.Windows.Forms.VisualStyles.CheckBoxState.MixedNormal
                      : System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal;
            var sz = CheckBoxRenderer.GetGlyphSize(e.Graphics, state);
            var pt = new Point(e.CellBounds.X + (e.CellBounds.Width - sz.Width) / 2, e.CellBounds.Y + (e.CellBounds.Height - sz.Height) / 2);
            CheckBoxRenderer.DrawCheckBox(e.Graphics, pt, state);
            e.Handled = true;
        };
        grid.ColumnHeaderMouseClick += (_, e) =>
        {
            if (e.ColumnIndex != 0 || rows == null) return;
            bool tick = !AllTicked();
            busyEdit = true;
            foreach (DataGridViewRow gr in grid.Rows)
            {
                var r = (Row)gr.Tag;
                if (!Selectable(r)) continue;
                r.Apply = tick; gr.Cells["Apply"].Value = tick;
            }
            busyEdit = false;
            grid.InvalidateCell(0, -1);
        };
        grid.CellValueChanged += (_, e) => { if (e.ColumnIndex == 0) grid.InvalidateCell(0, -1); };

        btnBrowse.Click += (_, _) =>
        {
            using var d = new FolderBrowserDialog { SelectedPath = txtFolder.Text };
            if (d.ShowDialog(this) == DialogResult.OK) txtFolder.Text = d.SelectedPath;
        };
        btnScan.Click += async (_, _) => await ScanAsync();
        btnStop.Click += (_, _) => cts?.Cancel();
        btnApply.Click += async (_, _) => await ApplyAsync();
        btnUndo.Click += (_, _) => Undo();
        btnSettings.Click += (_, _) => ShowSettings();
        btnFindCover.Click += async (_, _) => await PreviewCoverAsync();
        grid.CurrentCellDirtyStateChanged += (_, _) => { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
        grid.CellValueChanged += OnCellChanged;

        // drag and drop: a folder (or a file, meaning its folder) dropped anywhere on the window is scanned
        foreach (var c in new Control[] { this, root, toolbar, row1, row2, row3, txtFolder, grid, split, split.Panel1, split.Panel2, preview, pic, picInfo, bottom, status })
        {
            c.AllowDrop = true;
            c.DragEnter += OnDragEnter;
            c.DragOver += OnDragEnter;
            c.DragDrop += OnDragDrop;
        }
        // started with a folder (dropped on the exe or its icon): scan it straight away
        Shown += async (_, _) => { if (Directory.Exists(txtFolder.Text.Trim())) await ScanAsync(); };
    }

    static string DroppedFolder(DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return null;
        var p = paths[0];
        if (Directory.Exists(p)) return p;
        if (File.Exists(p)) return Path.GetDirectoryName(p);
        return null;
    }

    void OnDragEnter(object sender, DragEventArgs e)
    {
        bool ok = !btnStop.Enabled && DroppedFolder(e) != null;   // not while a scan or apply is running
        e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None;
    }

    async void OnDragDrop(object sender, DragEventArgs e)
    {
        var folder = DroppedFolder(e);
        if (folder == null || btnStop.Enabled) return;
        txtFolder.Text = folder;
        Activate();
        await ScanAsync();
    }

    // the select-all box ticks every row; Apply simply skips rows that have nothing to do
    static bool Selectable(Row r) => true;
    bool AllTicked() => rows != null && rows.Count > 0 && rows.All(r => r.Apply);
    bool AnyTicked() => rows != null && rows.Any(r => r.Apply);

    void Say(string s) { if (InvokeRequired) BeginInvoke(() => status.Text = s); else status.Text = s; }

    void Busy(bool on)
    {
        btnScan.Enabled = btnApply.Enabled = btnUndo.Enabled = !on;
        if (!on) btnApply.Enabled = rows != null;
        btnStop.Enabled = on; bar.Visible = on;
    }

    Options Opt() => new() { DownloadCovers = chkCovers.Checked, UpgradeCovers = chkUpgrade.Checked, Flatten = radMerge.Checked, PictureFolders = chkPicFolders.Checked, MarkAgm = chkAgm.Checked };

    async Task ScanAsync()
    {
        var folder = txtFolder.Text.Trim();
        if (!Directory.Exists(folder)) { MessageBox.Show(this, "Folder not found."); return; }
        Busy(true);
        cts = new CancellationTokenSource();
        try
        {
            var opt = Opt();
            rows = await Task.Run(() => Engine.Scan(folder, opt, Say, cts.Token));
            ShowRows();
            int ticked = rows.Count(r => r.Apply);
            int check = rows.Count(r => r.Type == "video" && r.Unsure);
            int dups = rows.Count(r => r.Dup != "");
            Say($"{ticked} rows ticked. {check} titles are yellow: not fully confirmed, check them before applying (rows still missing a date, name or resolution are skipped)." +
                (dups > 0 ? $" {dups} smaller copies marked dup." : "") + " Grey rows are left alone.");
            if (Web.Offline) { Say(Web.OfflineMessage); MessageBox.Show(this, Web.OfflineMessage, "No internet connection", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
        catch (OperationCanceledException) { Say("Scan stopped."); }
        catch (Exception e) { Say("Scan failed: " + e.Message); }
        Busy(false);
    }

    void ShowRows()
    {
        busyEdit = true;
        grid.Rows.Clear();
        foreach (var r in rows)
        {
            int i = grid.Rows.Add(r.Apply, r.IsDisc ? "disc" : r.Type, r.Folder, r.OldName, r.Code, r.Date, r.English, r.Japanese, r.Res, r.Suffix, r.NewName, r.Cover, r.Genre, r.Sources, r.Note);
            var gr = grid.Rows[i]; gr.Tag = r;
            if (r.NoCode || (r.AlreadyNamed && !r.Apply)) gr.DefaultCellStyle.ForeColor = Color.Gray;
            else if (r.Flag) gr.DefaultCellStyle.BackColor = Color.MistyRose;   // marked AGm, for you to delete
            else if (r.Unsure || (!r.Apply && !r.AlreadyNamed)) gr.DefaultCellStyle.BackColor = Color.LightYellow;
            if (r.AlreadyNamed || r.Type == "reorder" || r.Flag) foreach (var n in new[] { "Code", "Date", "English", "Japanese", "Res", "Suffix" }) gr.Cells[n].ReadOnly = true;
        }
        busyEdit = false;
        grid.InvalidateCell(0, -1);
    }

    void SetCell(DataGridViewRow gr, string col, object v) { gr.Cells[col].Value = v; }

    void OnCellChanged(object s, DataGridViewCellEventArgs e)
    {
        if (busyEdit || e.RowIndex < 0) return;
        busyEdit = true;
        try
        {
            var gr = grid.Rows[e.RowIndex]; var r = (Row)gr.Tag;
            var name = grid.Columns[e.ColumnIndex].Name;
            var val = (gr.Cells[name].Value?.ToString() ?? "").Trim();
            if (name == "Apply")
            {
                r.Apply = (bool)(gr.Cells["Apply"].Value ?? false);
                // the video's cover and extra pictures go with it
                foreach (DataGridViewRow o in grid.Rows)
                {
                    var x = (Row)o.Tag;
                    if (x == r.CoverRow || (x.Type is "extra" or "pictures" && x.Video == r)) { x.Apply = r.Apply; SetCell(o, "Apply", r.Apply); }
                }
                return;
            }
            switch (name)
            {
                case "Code": r.Code = val.ToUpperInvariant(); break;
                case "Date": r.Date = val; break;
                case "English": r.English = val.ToLowerInvariant(); Engine.RememberName(r.Japanese, r.English); break;
                case "Japanese": r.Japanese = val; break;
                case "Res": r.Res = val.TrimEnd('p', 'P'); break;
                case "Suffix": r.Suffix = val; break;
            }
            Engine.Refresh(r); SetCell(gr, "NewName", r.NewName);
            // details of a release are shared by every row with the same code; a cover follows its video's resolution and suffix
            foreach (DataGridViewRow o in grid.Rows)
            {
                var x = (Row)o.Tag;
                if (x == r || x.AlreadyNamed) continue;
                bool sameCode = x.Code == r.Code && (name is "Date" or "English" or "Japanese");
                bool myCover = x == r.CoverRow && (name is "Res" or "Suffix");
                if (!sameCode && !myCover) continue;
                switch (name)
                {
                    case "Date": x.Date = r.Date; break;
                    case "English": x.English = r.English; break;
                    case "Japanese": x.Japanese = r.Japanese; break;
                    case "Res": x.Res = r.Res; break;
                    case "Suffix": x.Suffix = r.Suffix; break;
                }
                SetCell(o, name, name == "English" ? r.English : name == "Res" ? r.Res : val);
                Engine.Refresh(x); SetCell(o, "NewName", x.NewName);
            }
            // extra pictures take their name from their video
            foreach (DataGridViewRow o in grid.Rows)
            {
                var x = (Row)o.Tag;
                if (x.Type != "extra" && !(x.Type == "pictures" && x.Video != null)) continue;
                Engine.Refresh(x); SetCell(o, "NewName", x.NewName);
            }
        }
        finally { busyEdit = false; }
    }

    async Task PreviewCoverAsync()
    {
        if (grid.CurrentRow?.Tag is not Row r || r.Code == "") { picInfo.Text = "Select a row that has a release code."; return; }
        picInfo.Text = "Searching covers for " + r.Code + "...";
        var code = r.Code; var info = r.Info;
        var best = await Task.Run(() => Covers.Find(code, info ?? Sources.Lookup(code, "")));
        if (best == null) { pic.Image = null; picInfo.Text = "No cover found online for " + code; return; }
        using var ms = new MemoryStream(best.Data);
        pic.Image = Image.FromStream(ms);
        picInfo.Text = code + ": " + best.Description;
    }

    async Task ApplyAsync()
    {
        if (rows == null) return;
        foreach (var r in rows.Where(r => r.Apply && r.NoCode)) r.Apply = false;   // nothing to rename
        foreach (var r in rows.Where(r => r.Apply && !r.AlreadyNamed && !r.NoCode && !Engine.Ready(r))) { r.Apply = false; r.Note += "missing date/name/resolution; "; }
        Engine.CheckClashes(rows);
        ShowRows();
        var opt = Opt();
        int n = rows.Count(r => r.Apply && !r.AlreadyNamed);
        var msg = $"Rename {n} files";
        if (opt.DownloadCovers) msg += ", download missing covers (largest found, back+front side by side when possible)";
        if (opt.UpgradeCovers) msg += ", replace smaller covers";
        if (opt.Flatten) msg += ", move ALL files into the top folder and remove emptied subfolders";
        int unsure = rows.Count(r => r.Apply && r.Type == "video" && r.Unsure);
        msg += "?" + (unsure > 0 ? $"\n\n{unsure} of the ticked titles are yellow (not fully confirmed by two sources)." : "") +
               "\n\nEverything is logged so it can be undone.";
        if (MessageBox.Show(this, msg, "Confirm", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        Busy(true);
        var folder = txtFolder.Text.Trim();
        try
        {
            var res = await Task.Run(() => Engine.Apply(folder, rows, opt, Say));
            Say(res); MessageBox.Show(this, res);
            rows = null; grid.Rows.Clear();
        }
        catch (Exception e) { Say("Apply failed: " + e.Message); }
        Busy(false);
        btnApply.Enabled = false;
    }

    void Undo()
    {
        using var d = new OpenFileDialog { Filter = "Renamer log|_renamer-log-*.csv;_rename-log-*.csv;_move-log-*.csv;_cover-log-*.csv|CSV|*.csv", InitialDirectory = txtFolder.Text };
        if (d.ShowDialog(this) != DialogResult.OK) return;
        var q = $"Undo every change in\n{d.FileName}?\n\nRenamed and moved files go back to their old names and folders. Covers that were added are DELETED, and replaced covers are put back.";
        if (MessageBox.Show(this, q, "Confirm undo", MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        var res = Engine.Undo(d.FileName); Say(res); MessageBox.Show(this, res);
    }

    void ShowSettings()
    {
        // laid out by a grid that sizes itself, so it reads correctly at any display scaling
        using var f = new Form { Text = "Settings", Icon = AppIcon, ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.Dpi, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false };
        int wrap = S(520);
        var g = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, Padding = new Padding(S(10)), Dock = DockStyle.Fill };
        g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize)); g.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        Label Lbl(string t, bool bold = false, Color? c = null) => new() { Text = t, AutoSize = true, MaximumSize = new Size(wrap, 0), Margin = new Padding(3, 6, 3, 3),
            Font = bold ? new Font(Font, FontStyle.Bold) : Font, ForeColor = c ?? SystemColors.ControlText };
        TextBox Box(string t) => new() { Text = t, Width = S(400), Anchor = AnchorStyles.Left | AnchorStyles.Right };
        void Full(Control c) { g.Controls.Add(c); g.SetColumnSpan(c, 2); }

        Full(Lbl("DMM / FANZA affiliate API (optional)", true));
        Full(Lbl("Free sign-up at affiliate.dmm.com. Adds dates, cast and genres for titles the shops don't list, such as adult-label releases.", c: Color.DimGray));
        var t1 = Box(Sources.DmmApiId); g.Controls.Add(Lbl("API ID")); g.Controls.Add(t1);
        var t2 = Box(Sources.DmmAffiliateId); g.Controls.Add(Lbl("Affiliate ID")); g.Controls.Add(t2);

        var fp = Lbl("Releases you don't keep", true); fp.Margin = new Padding(3, S(14), 3, 3); Full(fp);
        Full(Lbl($"Files of these labels only get \" {Engine.FlagMark}\" added to their name, so you can find and delete them. Nothing is looked up or downloaded for them. Releases listed as junior idol are marked too.", c: Color.DimGray));
        var tF = Box(string.Join(", ", Engine.FlagLabels.OrderBy(x => x))); g.Controls.Add(Lbl("Labels (e.g. ICDV)")); g.Controls.Add(tF);

        var sp = Lbl("Web search (last resort)", true); sp.Margin = new Padding(3, S(14), 3, 3); Full(sp);
        Full(Lbl("Tried in this order. Anything found this way is left unticked for you to check.", c: Color.DimGray));
        var cY = new CheckBox { Text = "Yahoo! JAPAN", Checked = Sources.UseYahoo, AutoSize = true }; Full(cY);
        var cS = new CheckBox { Text = "SearXNG", Checked = Sources.UseSearx, AutoSize = true };
        var tS = Box(Sources.SearxUrl); g.Controls.Add(cS); g.Controls.Add(tS);
        g.Controls.Add(new Label { AutoSize = true }); g.Controls.Add(Lbl("Put %s where the search words go, e.g. https://example.org/search?q=%s", c: Color.DimGray));
        var cB = new CheckBox { Text = "Bing", Checked = Sources.UseBing, AutoSize = true }; Full(cB);

        var ap = Lbl("Local AI model (optional)", true); ap.Margin = new Padding(3, S(14), 3, 3); Full(ap);
        Full(Lbl("A model you run yourself (Ollama, LM Studio, llama.cpp …). It reads only the search snippets, and its answers are used only if they appear in those snippets.", c: Color.DimGray));
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(400) };
        mode.Items.AddRange(new object[] { "Off", "When a search engine is rate-limiting", "For every unsure result (default)", "For every title (fills and double-checks everything; slower)" });
        mode.SelectedIndex = Ai.Mode switch { "off" => 0, "ratelimited" => 1, "always" => 3, _ => 2 };
        g.Controls.Add(Lbl("Use it")); g.Controls.Add(mode);
        var style = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(220) };
        style.Items.AddRange(new object[] { "Ollama", "OpenAI-compatible (LM Studio, llama.cpp, vLLM …)" });
        style.SelectedIndex = Ai.Style == "openai" ? 1 : 0;
        g.Controls.Add(Lbl("API style")); g.Controls.Add(style);
        var tU = Box(Ai.Url); g.Controls.Add(Lbl("Server address")); g.Controls.Add(tU);
        var tM = Box(Ai.Model); g.Controls.Add(Lbl("Model")); g.Controls.Add(tM);
        var tK = Box(Ai.Key); tK.UseSystemPasswordChar = true; g.Controls.Add(Lbl("API key (if needed)")); g.Controls.Add(tK);
        style.SelectedIndexChanged += (_, _) =>
        {
            if (style.SelectedIndex == 1 && tU.Text.Contains(":11434")) tU.Text = "http://localhost:1234/v1";
            if (style.SelectedIndex == 0 && tU.Text.Contains(":1234")) tU.Text = "http://localhost:11434";
        };
        var test = Btn("Test connection");
        var setup = Btn("Set up Ollama...");
        // asks first, saying what will be downloaded, then opens a console window that shows the progress
        void OfferSetup()
        {
            var model = tM.Text.Trim();
            if (!Ai.SafeModelName(model)) { MessageBox.Show(f, "Enter a model name first, e.g. " + Ai.DefaultModel, "Local AI"); return; }
            var have = Ai.LocalModels();
            if (have != null && have.Any(n => n == model || n == model + ":latest"))
            { MessageBox.Show(f, $"Ollama is running and '{model}' is already installed. Press Test connection.", "Local AI"); return; }
            var what = new List<string>();
            if (!Ai.OllamaInstalled) what.Add("• Ollama, from ollama.com, installed with winget (about 1.8 GB download)");
            what.Add($"• The model '{model}'" + (model == Ai.DefaultModel ? " (about 6.1 GB)" : model == "qwen2.5:7b" ? " (about 4.7 GB)" :" (size depends on the model)"));
            var q = "Set up the local AI on this PC?\n\n" + string.Join("\n", what) +
                    (!Ai.OllamaInstalled ? "\n\nInstalling accepts Ollama's licence." : "") +
                    "\n\nA window shows the progress. When it says Done, press Test connection.";
            if (MessageBox.Show(f, q, "Set up local AI", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try
            {
                Ai.StartSetup(model);
                style.SelectedIndex = 0; tU.Text = "http://localhost:11434";
                if (mode.SelectedIndex == 0) mode.SelectedIndex = 2;
            }
            catch (Exception ex) { MessageBox.Show(f, "Could not start the setup: " + ex.Message + "\n\nYou can install Ollama yourself from ollama.com.", "Local AI"); }
        }
        setup.Click += (_, _) => OfferSetup();
        test.Click += async (_, _) =>
        {
            var (os, ou, om, ok2) = (Ai.Style, Ai.Url, Ai.Model, Ai.Key);
            Ai.Style = style.SelectedIndex == 1 ? "openai" : "ollama"; Ai.Url = tU.Text.Trim(); Ai.Model = tM.Text.Trim(); Ai.Key = tK.Text;
            test.Enabled = false;
            var res = await Task.Run(Ai.Test);
            (Ai.Style, Ai.Url, Ai.Model, Ai.Key) = (os, ou, om, ok2);
            test.Enabled = true;
            bool offer = style.SelectedIndex == 0 && tU.Text.Contains("localhost") && (res.StartsWith("No AI server") || res.Contains("is NOT on the server"));
            if (offer)
            {
                if (MessageBox.Show(f, res + "\n\nSet it up now?", "Local AI", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes) OfferSetup();
            }
            else MessageBox.Show(f, res, "Local AI");
        };
        var aiButtons = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        aiButtons.Controls.Add(test); aiButtons.Controls.Add(setup);
        g.Controls.Add(new Label { AutoSize = true }); g.Controls.Add(aiButtons);

        var btns = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, S(12), 0, 0) };
        var ok = Btn("Save"); ok.DialogResult = DialogResult.OK;
        var cancel = Btn("Cancel"); cancel.DialogResult = DialogResult.Cancel;
        btns.Controls.Add(cancel); btns.Controls.Add(ok); Full(btns);
        f.Controls.Add(g); f.AcceptButton = ok; f.CancelButton = cancel;
        if (f.ShowDialog(this) != DialogResult.OK) return;
        if (cS.Checked && !tS.Text.Contains("%s")) { MessageBox.Show(this, "The SearXNG address needs %s where the search words go."); return; }
        Sources.DmmApiId = t1.Text.Trim(); Sources.DmmAffiliateId = t2.Text.Trim();
        Engine.FlagLabels = new HashSet<string>(tF.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().ToUpperInvariant()), StringComparer.OrdinalIgnoreCase);
        Sources.UseYahoo = cY.Checked; Sources.UseSearx = cS.Checked; Sources.UseBing = cB.Checked; Sources.SearxUrl = tS.Text.Trim();
        Ai.Mode = mode.SelectedIndex switch { 0 => "off", 1 => "ratelimited", 3 => "always", _ => "unsure" }; Ai.Unreachable = false; Ai.Style = style.SelectedIndex == 1 ? "openai" : "ollama"; Ai.Url = tU.Text.Trim(); Ai.Model = tM.Text.Trim(); Ai.Key = tK.Text;
        try { Program.SaveSettings(); Say("Settings saved."); } catch (Exception e) { Say("Could not save settings: " + e.Message); }
    }
}
