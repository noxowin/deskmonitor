using System;
using System.Windows;

namespace deskmonitor
{
    public partial class PluginWindow : Window
    {
        internal readonly InstalledPlugin File;
        internal PluginWindow(InstalledPlugin file, Action<string,string,bool> visibility)
        {
            File = file;
            InitializeComponent();
            Caption.Text = file.Name;
            Title = file.Name + " · DeskMonitor";
            Readings.RowVisibilityChanged += visibility;
            Readings.Visibility = file.Manifest.DevicePanel ? Visibility.Collapsed : Visibility.Visible;
        }

        internal void Update(PluginSection section)
        {
            if (File.Manifest.DevicePanel) Devices.Refresh(section);
            else Readings.Refresh(section);
        }
    }
}
