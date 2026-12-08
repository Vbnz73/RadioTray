using System.Windows;

namespace RadioTray.Prototype
{
    public partial class ProfileNameDialog : Window
    {
        public ProfileNameDialog()
        {
            InitializeComponent();
            Loaded += (sender, args) => ProfileNameTextBox.Focus();
        }

        public string ProfileName => ProfileNameTextBox.Text.Trim();

        private void CreateButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ProfileName))
            {
                MessageBox.Show("Введите название профиля.", "RadioTray",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                ProfileNameTextBox.Focus();
                return;
            }

            DialogResult = true;
        }
    }
}