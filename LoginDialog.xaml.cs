using System.Windows;
namespace CrystalPlayer;
public partial class LoginDialog : Window {
 public string ServerUrl=>UrlBox.Text.Trim(); public string Username=>UserBox.Text.Trim(); public string Password=>PassBox.Password;
 public LoginDialog(){InitializeComponent();}
 void Close_Click(object sender,RoutedEventArgs e){Close();}
 void Connect_Click(object sender,RoutedEventArgs e){if(string.IsNullOrWhiteSpace(ServerUrl)||string.IsNullOrWhiteSpace(Username)){MessageBox.Show("请填写服务器地址和用户名。");return;} DialogResult=true;}
}
