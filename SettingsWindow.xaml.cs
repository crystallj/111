using System.Windows;
using System.Windows.Input;

namespace CrystalPlayer;

public partial class SettingsWindow : Window
{
    public bool Saved { get; private set; }

    public SettingsWindow(AppSettings settings)
    {
        InitializeComponent();
        RestoreServerCheck.IsChecked = settings.RestoreLastServer;
        TmdbKeyBox.Text = settings.TmdbApiKey ?? "";
        var volume = Math.Clamp(settings.DefaultVolume, 0, 100);
        VolumeSlider.Value = volume;
        var batch = settings.PosterBatchSize > 0 ? settings.PosterBatchSize : 60;
        for (var i = 0; i < BatchBox.Items.Count; i++)
        {
            if ((BatchBox.Items[i] as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString() == batch.ToString())
            {
                BatchBox.SelectedIndex = i;
                break;
            }
        }
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeValue != null) VolumeValue.Text = $"{(int)e.NewValue}%";
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        SettingsValues = new SettingsValues
        {
            RestoreLastServer = RestoreServerCheck.IsChecked == true,
            DefaultVolume = (int)VolumeSlider.Value,
            PosterBatchSize = int.TryParse((BatchBox.SelectedItem as System.Windows.Controls.ComboBoxItem)?.Tag?.ToString(), out var n) ? n : 60,
            TmdbApiKey = TmdbKeyBox.Text.Trim()
        };
        Saved = true;
        // 主窗口用 ShowDialog() 的返回值判断是否保存；必须设置 DialogResult，
        // 否则点“保存”会被当成取消，所有设置都不会写入 settings.json。
        DialogResult = true;
        Close();
    }

    public SettingsValues? SettingsValues { get; private set; }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Close();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
}

public sealed class SettingsValues
{
    public bool RestoreLastServer { get; set; }
    public int DefaultVolume { get; set; }
    public int PosterBatchSize { get; set; }
    public string TmdbApiKey { get; set; } = "";
}
