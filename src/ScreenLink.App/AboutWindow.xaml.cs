using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using ScreenLink.Core.Licensing;

namespace ScreenLink.App;

public partial class AboutWindow : Window
{
    private const string CnbHome = "https://cnb.cool/huoxingciwei/YDScreenLink";
    private const string CnbDl = "https://cnb.cool/huoxingciwei/YDScreenLink/-/releases";
    private const string GhHome = "https://github.com/nyzhaodan/YDScreenLink";
    private const string GhDl = "https://github.com/nyzhaodan/YDScreenLink/releases";

    /// <summary>激活成功后触发，主界面据此刷新分辨率选项。</summary>
    public event Action? LicenseChanged;

    public AboutWindow()
    {
        InitializeComponent();
        MachineIdText.Text = License.MachineId;
        var v = System.Reflection.Assembly.GetExecutingAssembly().GetName().Version;
        VerText.Text = v == null ? "v1.1.0" : $"v{v.Major}.{v.Minor}.{v.Build}";
        RefreshEdition();
    }

    private void RefreshEdition()
    {
        if (License.IsPro)
        {
            EditionText.Text = "高级版 · 可到 4K";
            EditionText.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xC2, 0xA8));
            KeyBox.IsEnabled = false;
            ActivateBtn.IsEnabled = false;
            ActivateMsg.Text = "已激活，感谢支持！";
            ActivateMsg.Foreground = new SolidColorBrush(Color.FromRgb(0x00, 0xC2, 0xA8));
        }
        else
        {
            EditionText.Text = "免费版 · 最高 720P";
            EditionText.Foreground = Brushes.White;
        }
    }

    private void CopyMidBtn_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(License.MachineId); ActivateMsg.Text = "机器码已复制"; }
        catch { }
    }

    private void ActivateBtn_Click(object sender, RoutedEventArgs e)
    {
        var key = KeyBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            ActivateMsg.Text = "先把激活码填进来";
            ActivateMsg.Foreground = Brushes.Orange;
            return;
        }

        if (License.TryActivate(key))
        {
            RefreshEdition();
            LicenseChanged?.Invoke();
        }
        else
        {
            ActivateMsg.Text = "激活码不对 · 确认是不是这台机器的码";
            ActivateMsg.Foreground = Brushes.OrangeRed;
        }
    }

    private void OpenCnb_Click(object sender, RoutedEventArgs e) => Open(CnbHome);
    private void OpenCnbDl_Click(object sender, RoutedEventArgs e) => Open(CnbDl);
    private void OpenGh_Click(object sender, RoutedEventArgs e) => Open(GhHome);
    private void OpenGhDl_Click(object sender, RoutedEventArgs e) => Open(GhDl);

    private static void Open(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}