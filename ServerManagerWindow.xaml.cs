using System.Windows;
using System.Windows.Input;

namespace CrystalPlayer;

public sealed class ServerRow
{
    public SavedServer Server { get; }
    public string Status { get; }
    public ServerRow(SavedServer server, bool isCurrent)
    {
        Server = server;
        Status = isCurrent ? "当前连接" : "未连接";
    }
}

/// <summary>服务器中心只负责交互，实际的登录、保存与删除仍由 MainWindow 的业务逻辑执行。</summary>
public partial class ServerManagerWindow : Window
{
    private readonly List<SavedServer> servers;
    private readonly string? currentUrl;
    private readonly Action addServer;
    private readonly Action<SavedServer, string> renameServer;
    private readonly Action<SavedServer> deleteServer;
    private readonly Action<SavedServer> switchServer;

    public ServerManagerWindow(
        List<SavedServer> servers,
        string? currentUrl,
        Action addServer,
        Action<SavedServer, string> renameServer,
        Action<SavedServer> deleteServer,
        Action<SavedServer> switchServer)
    {
        InitializeComponent();
        this.servers = servers;
        this.currentUrl = currentUrl;
        this.addServer = addServer;
        this.renameServer = renameServer;
        this.deleteServer = deleteServer;
        this.switchServer = switchServer;
        Refresh();
    }

    private void Refresh()
    {
        var rows = servers.Select(x => new ServerRow(x,
            string.Equals(x.Url, currentUrl, StringComparison.OrdinalIgnoreCase))).ToList();
        ServerList.ItemsSource = rows;
        if (rows.Count > 0) ServerList.SelectedIndex = 0;
    }

    private SavedServer? Selected =>
        (ServerList.SelectedItem as ServerRow)?.Server;

    private void ServerList_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var server = Selected;
        RenameBox.Text = server?.Name ?? "";
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        addServer();
        Refresh();
    }

    private void Rename_Click(object sender, RoutedEventArgs e)
    {
        var server = Selected;
        if (server == null)
        {
            MessageBox.Show("请先选择一个服务器。", "Crystal Player");
            return;
        }
        if (string.IsNullOrWhiteSpace(RenameBox.Text))
        {
            MessageBox.Show("请输入新的服务器名称。", "Crystal Player");
            return;
        }
        renameServer(server, RenameBox.Text.Trim());
        Refresh();
    }

    private void Switch_Click(object sender, RoutedEventArgs e)
    {
        var server = Selected;
        if (server == null) { MessageBox.Show("请先选择服务器。", "Crystal Player"); return; }
        switchServer(server);
        Close();
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        var server = Selected;
        if (server == null) { MessageBox.Show("请先选择服务器。", "Crystal Player"); return; }
        deleteServer(server);
        Refresh();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { Close(); e.Handled = true; }
    }
}
