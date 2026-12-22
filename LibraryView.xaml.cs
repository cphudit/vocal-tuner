using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VocalTuner.Library;
using Feedback = VocalTuner.Coach.Feedback;

namespace VocalTuner;

/// <summary>Library page: every recorded take by song and date, with its picture. Titles can be renamed, takes searched and deleted.</summary>
public partial class LibraryView : UserControl
{
    MainWindow? M;
    string Lang => M?.S.CoachLang == "th" ? "th" : "en";
    string L(string th, string en) => Feedback.L(Lang, th, en);
    List<TakeLabel> all = new();
    bool dirty = true;
    string? renaming;

    public LibraryView() => InitializeComponent();

    public void Init(MainWindow main)
    {
        M = main;
        SearchBox.TextChanged += (_, _) => Build();
        OpenBtn.Click += (_, _) => PickFile();
        IsVisibleChanged += (_, _) => { if (IsVisible && dirty) Refresh(); };
    }

    /// <summary>Reloads the labels from disk (only does the work while the page is showing).</summary>
    public void Refresh()
    {
        if (M == null) return;
        if (!IsVisible) { dirty = true; return; }
        dirty = false;
        all = LabelStore.LoadAll();
        Build();
    }

    void Build()
    {
        if (M == null) return;
        HeadTxt.Text = L("เทคทั้งหมด", "ALL TAKES");
        SearchBox.ToolTip = SearchHint.Text = L("ค้นหาจากชื่อเพลง", "Search by song title");
        SearchHint.Visibility = SearchBox.Text == "" ? Visibility.Visible : Visibility.Collapsed;
        OpenBtn.Content = LinkText(L("เปิดไฟล์เสียง…", "Open audio file…"), "Sub");
        OpenBtn.ToolTip = L("ฟังไฟล์ที่ export ไว้พร้อมกราฟโน้ต", "Play a file you exported, with its note graph");
        var shown = LabelStore.Filter(all, SearchBox.Text);
        CountTxt.Text = all.Count == 0 ? "" : shown.Count == all.Count ? all.Count.ToString() : shown.Count + " / " + all.Count;
        SearchBox.Parent.SetValue(UIElement.VisibilityProperty, all.Count == 0 ? Visibility.Collapsed : Visibility.Visible);
        EmptyTxt.Text = all.Count == 0
            ? L("ยังไม่มีเทค อัดสักเทคแล้วจะมาอยู่ตรงนี้", "No takes yet. Record one and it will appear here.")
            : shown.Count == 0 ? L("ไม่เจอเพลงที่ค้นหา", "No song matches your search.") : "";
        RowsPanel.Children.Clear();
        foreach (var l in shown.Take(200)) RowsPanel.Children.Add(Row(l));
    }

    UIElement Row(TakeLabel l)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // picture
        var thumb = new Border { Width = 96, Height = 54, CornerRadius = new CornerRadius(6), ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center };
        thumb.SetResourceReference(Border.BackgroundProperty, "Muted");
        if (Picture(l) is { } bi) thumb.Child = new Image { Source = bi, Stretch = Stretch.UniformToFill };
        grid.Children.Add(thumb);

        // title + details
        var info = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(info, 1);
        if (renaming == l.Id) info.Children.Add(RenameBox(l));
        else
        {
            var title = new TextBlock
            {
                Text = l.Title, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis, Cursor = Cursors.IBeam,
                ToolTip = L("คลิกเพื่อแก้ชื่อเพลง", "Click to rename"),
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, l.TitleSource == "none" ? "Faint" : "Text");
            title.MouseLeftButtonUp += (_, _) => { renaming = l.Id; Build(); };
            info.Children.Add(title);
        }
        var det = new TextBlock
        {
            Text = l.When.ToString("d MMM yyyy · HH:mm", CultureInfo.InvariantCulture) + "  ·  " + Feedback.Time(l.Duration),
            FontFamily = Theme.Mono, FontSize = 12, Margin = new Thickness(0, 3, 0, 0),
        };
        det.SetResourceReference(TextBlock.ForegroundProperty, "Sub");
        info.Children.Add(det);

        string? file = l.Exports.FirstOrDefault(File.Exists);
        if (file != null)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 3, 0, 0) };
            var mark = new TextBlock { Text = L("export แล้ว", "Exported"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            mark.SetResourceReference(TextBlock.ForegroundProperty, "Green");
            line.Children.Add(mark);
            string path = file;
            var listen = new Button { Style = (Style)FindResource("Link"), Margin = new Thickness(10, 0, 0, 0), Content = LinkText(L("ฟังพร้อมโน้ต", "Listen with notes"), "Accent") };
            listen.Click += (_, _) => M?.OpenFile(path, l);
            line.Children.Add(listen);
            var show = new Button { Style = (Style)FindResource("Link"), Margin = new Thickness(10, 0, 0, 0), Content = LinkText(L("เปิดโฟลเดอร์", "Show file"), "Sub") };
            show.Click += (_, _) => { if (File.Exists(path)) Process.Start("explorer.exe", $"/select,\"{path}\""); };
            line.Children.Add(show);
            info.Children.Add(line);
        }
        grid.Children.Add(info);

        // delete
        var del = new Button { Style = (Style)FindResource("Icon"), Width = 28, Height = 28, ToolTip = L("ลบเทคนี้", "Delete this take"), VerticalAlignment = VerticalAlignment.Center };
        var x = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L8,8 M8,0 L0,8"), StrokeThickness = 1.5, Width = 9, Height = 9, Stretch = Stretch.Uniform };
        x.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "Faint");
        del.Content = x;
        Grid.SetColumn(del, 2);
        del.Click += (_, _) =>
        {
            if (!ConfirmDialog.Ask(Window.GetWindow(this), L("ลบเทค", "Delete take"),
                L($"ลบ \"{l.Title}\" ({l.When:d MMM HH:mm}) ออกจากรายการ? ไฟล์เสียงที่ export ไว้จะไม่ถูกลบ", $"Remove \"{l.Title}\" ({l.When:d MMM HH:mm}) from the Library? Audio files you exported are not deleted."),
                L("ลบ", "Delete"))) return;
            LabelStore.Delete(l.Id);
            if (M?.Session?.Label is { } cur && cur.Id == l.Id) cur.Removed = true;   // an export from the review window must not bring it back
            all.Remove(l);
            Build();
        };
        grid.Children.Add(del);

        var card = new Border { Style = (Style)FindResource("Card"), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 8), Child = grid };
        return card;
    }

    static TextBlock LinkText(string text, string brush)
    {
        var t = new TextBlock { Text = text, FontSize = 12, TextDecorations = TextDecorations.Underline };
        t.SetResourceReference(TextBlock.ForegroundProperty, brush);
        return t;
    }

    void PickFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = L("เลือกไฟล์ที่จะฟัง", "Choose a file to play"),
            Filter = L("ไฟล์เสียง", "Audio files") + "|*.wav;*.mp3;*.m4a;*.flac;*.aac;*.wma;*.aiff|" + L("ทุกไฟล์", "All files") + "|*.*",
            InitialDirectory = Directory.Exists(M!.S.LastDir) ? M.S.LastDir : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) M.OpenFile(dlg.FileName);
    }

    TextBox RenameBox(TakeLabel l)
    {
        var box = new TextBox { Style = (Style)FindResource("Field"), FontFamily = new FontFamily("Segoe UI"), MaxLength = 120, Text = l.Title == Titles.None ? "" : l.Title };
        bool cancel = false;
        void Commit()
        {
            if (renaming != l.Id) return;
            renaming = null;
            string typed = box.Text.Trim();
            string title = cancel ? l.Title : typed == "" ? Titles.None : typed;
            if (title != l.Title)
            {
                l.Title = title; l.TitleSource = typed == "" ? "none" : "manual";
                try { LabelStore.Save(l); } catch { }
                // the review window of the latest take holds its own copy of this label: keep both the same
                if (M?.Session?.Label is { } cur && cur.Id == l.Id) { cur.Title = l.Title; cur.TitleSource = l.TitleSource; }
            }
            Build();
        }
        box.LostFocus += (_, _) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; Commit(); }
            else if (e.Key == Key.Escape) { e.Handled = true; cancel = true; Commit(); }
        };
        box.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return box;
    }

    static BitmapImage? Picture(TakeLabel l)
    {
        try
        {
            string path = LabelStore.PicturePath(l.Id);
            if (!l.HasPicture || !File.Exists(path)) return null;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;            // read it now, so the file is never locked (delete works)
            bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bi.DecodePixelWidth = 192;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch { return null; }
    }
}
