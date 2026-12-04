using System.Windows;
namespace CrystalPlayer;
public partial class ChoiceDialog : Window {
 public int SelectedIndex=>Options.SelectedIndex;
 public ChoiceDialog(string title,List<string> options){InitializeComponent();Heading.Text=title;Options.ItemsSource=options;if(options.Count>0)Options.SelectedIndex=0;}
 void Close_Click(object sender,RoutedEventArgs e){Close();}
 void Ok_Click(object sender,RoutedEventArgs e){if(Options.SelectedIndex<0){MessageBox.Show("请先选择一项。");return;}DialogResult=true;}
}
