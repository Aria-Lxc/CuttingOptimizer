using System.IO;
using System.Windows.Media;

namespace CuttingOptimizer.Desktop;

public partial class MainWindow
{
    private record Palette(string Id, string Name, string Primary, string Ink, string Banner, string Tint, string Soft, string Canvas, string Line);
    private static readonly Palette[] Themes =
    [
        new("blue", "晴空蓝", "#1264CF", "#124D91", "#D5EBFF", "#E1F0FF", "#EEF7FF", "#F4F9FF", "#BCD9F5"),
        new("mint", "薄荷绿", "#007B60", "#075C4B", "#CCF5E8", "#DBF7EE", "#EDFCF6", "#F3FCF9", "#B3E3D5"),
        new("violet", "淡紫", "#7142C9", "#543297", "#E9DFFF", "#EEE7FF", "#F6F2FF", "#FAF8FF", "#D9CCF7"),
        new("pink", "樱花粉", "#D50967", "#84003D", "#FF99C6", "#FFC3DE", "#FFE1EF", "#FFEDF6", "#FF87B9")
    ];

    private void InitializeTheme(string path)
    {
        string? saved = null;
        try { saved = File.ReadAllText(path).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        ThemePicker.ItemsSource = Themes;
        ThemeButton.Click += (_, _) => ThemePopup.IsOpen = true;
        ThemeDone.Click += (_, _) => ThemePopup.IsOpen = false;
        ThemePopup.Opened += (_, _) => ThemePicker.Focus();
        ThemePanel.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            ThemePopup.IsOpen = false;
            ThemeButton.Focus();
            e.Handled = true;
        };
        ThemePicker.SelectedIndex = Math.Max(0, Array.FindIndex(Themes, t => t.Id == saved));
        ApplyTheme(Themes[ThemePicker.SelectedIndex]);
        ThemePicker.SelectionChanged += (_, _) =>
        {
            if (ThemePicker.SelectedIndex < 0) return;
            var theme = Themes[ThemePicker.SelectedIndex];
            ApplyTheme(theme);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, theme.Id);
                ThemeButton.ToolTip = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ThemeButton.ToolTip = "配色已应用，本次未能保存";
            }
        };
    }

    private void ApplyTheme(Palette theme)
    {
        // 计算状态和证明文字直接引用此画刷，切换时保留引用。
        Accent.Color = (Color)ColorConverter.ConvertFromString(theme.Primary);
        Resources["Accent"] = Accent;
        Resources["Ink"] = Paint(theme.Ink);
        Resources["Banner"] = Paint(theme.Banner);
        Resources["Tint"] = Paint(theme.Tint);
        Resources["Soft"] = Paint(theme.Soft);
        Resources["Canvas"] = Paint(theme.Canvas);
        Resources["Line"] = Paint(theme.Line);
        Resources["LeftPetals"] = theme.Id == "pink" ? DrawPetals(theme, false) : new DrawingImage();
        Resources["RightPetals"] = theme.Id == "pink" ? DrawPetals(theme, true) : new DrawingImage();
        Resources["BannerArt"] = DrawOrnament(theme, false);
        Resources["RunArt"] = DrawOrnament(theme, true);
    }
}
