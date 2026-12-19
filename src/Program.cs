using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Rare Organizer")]
[assembly: AssemblyDescription("Sort new files automatically.")]
[assembly: AssemblyProduct("Rare Organizer")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]

namespace RareOrganizer
{
    internal sealed class Program
    {
        private readonly Application app;
        private Window window;
        private readonly Forms.NotifyIcon tray;
        private readonly Settings settings;
        private readonly DispatcherTimer timer;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private string lastError;
        private Updates.Release availableUpdate;
        private bool updating;
        private bool scanning;
        private int scanPosted;
        private bool scanRequested;
        private bool quitting;
        private bool hadSettingsError;
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "Rare Organizer";

        [STAThread]
        private static void Main(string[] args)
        {
            bool first;
            using (var instance = new Mutex(true, @"Local\RareOrganizer.Window.v1", out first))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\RareOrganizer.Show.v1"))
            {
                if (!first)
                {
                    show.Set();
                    return;
                }

                var program = new Program();
                using (var signal = new ManualResetEvent(false))
                {
                    var registration = ThreadPool.RegisterWaitForSingleObject(show, (state, timedOut) =>
                    {
                        program.app.Dispatcher.BeginInvoke(new Action(program.ShowWindow));
                    }, null, Timeout.Infinite, false);
                    try
                    {
                        if (!args.Contains("--background")) program.ShowWindow();
                        program.app.Run();
                    }
                    finally
                    {
                        registration.Unregister(signal);
                        program.tray.Dispose();
                    }
                }
            }
        }

        private Program()
        {
            app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try { settings = Settings.Load(); }
            catch (Exception error)
            {
                settings = Settings.CreateDefault();
                hadSettingsError = true;
                ReportError("Couldn't load settings: " + error.Message);
            }

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("Open Rare Organizer", null, (sender, args) => ShowWindow());
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("Quit", null, (sender, args) => Quit());
            tray = new Forms.NotifyIcon { Text = "Rare Organizer", ContextMenuStrip = menu };
            tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location)
                ?? System.Drawing.SystemIcons.Application;
            tray.DoubleClick += (sender, args) => ShowWindow();
            tray.Visible = true;

            foreach (var location in settings.Locations.Where(location => location.Enabled))
                location.Watch = new Watch(location.Root);
            timer = new DispatcherTimer();
            timer.Tick += Scan;
            Scan(null, EventArgs.Empty);
        }

        private void CreateWindow()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                window = (Window)XamlReader.Load(stream);
            app.MainWindow = window;
            window.Closed += (sender, args) => window = null;
            window.SourceInitialized += (sender, args) =>
            {
                IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                int dark = 1;
                if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
            };
            Control<Button>("AddFolder").Click += (sender, args) => AddFolder();
            Control<Button>("SortExisting").Click += (sender, args) => QueueExisting();
            Control<Button>("CheckUpdates").Click += CheckUpdates;
            Control<TextBlock>("VersionLabel").Text = "v" + Updates.CurrentVersion;
            var startup = Control<CheckBox>("Startup");
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                startup.IsChecked = run != null && run.GetValue(RunName) != null;
            startup.Click += (sender, args) => SetStartup(startup);

            RefreshFolders();
            if (lastError != null) Footer.Text = lastError;
            RefreshUpdateButton();
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private TextBlock Footer { get { return Control<TextBlock>("Footer"); } }

        private T Control<T>(string name) where T : class
        {
            return (T)window.FindName(name);
        }

        private void ShowWindow()
        {
            if (quitting) return;
            if (window == null) CreateWindow();
            window.Show();
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            window.Activate();
        }

        private void Quit()
        {
            quitting = true;
            timer.Stop();
            foreach (var location in settings.Locations)
                if (location.Watch != null) location.Watch.Stop();
            tray.Visible = false;
            app.Shutdown();
        }

        private void SetStartup(CheckBox startup)
        {
            try
            {
                using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (startup.IsChecked == true)
                        run.SetValue(RunName, "\"" + Assembly.GetExecutingAssembly().Location + "\" --background");
                    else
                        run.DeleteValue(RunName, false);
                }
            }
            catch (Exception error)
            {
                startup.IsChecked = startup.IsChecked != true;
                ReportError("Couldn't change startup setting: " + error.Message);
            }
        }

        private void AddFolder()
        {
            string root;
            try { root = FolderPicker.Pick(window); }
            catch (System.Runtime.InteropServices.COMException error)
            {
                ReportError("Couldn't open folder picker: " + error.Message);
                return;
            }
            if (root == null) return;
            if (settings.Locations.Any(item => Settings.SamePath(item.Root, root)))
            {
                Footer.Text = "This folder is already in the list.";
                return;
            }
            string name = new DirectoryInfo(root).Name;
            settings.Locations.Add(new Location { Name = name, Root = root, Custom = true });
            Save();
            RefreshFolders();
        }

        private void QueueExisting()
        {
            int count = settings.Locations.Count(item => item.Watch != null);
            if (count == 0) return;
            if (MessageBox.Show(window,
                "Move the files already in the selected folders into category subfolders?", "Sort existing files",
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            foreach (var location in settings.Locations)
                if (location.Watch != null) location.Watch.QueueExisting();
            Footer.Text = "Existing files queued in the selected folders.";
            Scan(null, EventArgs.Empty);
        }

        private void Save()
        {
            try
            {
                if (hadSettingsError)
                {
                    settings.BackupUnreadableFile();
                    hadSettingsError = false;
                }
                settings.Save();
                Footer.Text = "Closing this window keeps sorting in the system tray.";
            }
            catch (Exception error)
            {
                Footer.Text = "Settings couldn't be saved.";
                ReportError("Couldn't save settings: " + error.Message);
            }
        }

        private void Wake()
        {
            if (Interlocked.Exchange(ref scanPosted, 1) != 0) return;
            app.Dispatcher.BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref scanPosted, 0);
                if (quitting) return;
                if (scanning) scanRequested = true;
                else if (!timer.IsEnabled || timer.Interval.TotalMilliseconds > 350)
                {
                    timer.Interval = TimeSpan.FromMilliseconds(350);
                    timer.Start();
                }
            }), DispatcherPriority.Background);
        }

        private async void Scan(object sender, EventArgs args)
        {
            if (quitting) return;
            if (scanning)
            {
                scanRequested = true;
                return;
            }
            timer.Stop();
            Watch[] watches = settings.Locations.Where(item => item.Watch != null).Select(item => item.Watch).ToArray();
            if (watches.Length == 0) return;
            scanning = true;
            int retry = 0;
            try
            {
                var errors = new List<string>();
                await Task.Run(() =>
                {
                    foreach (var watch in watches)
                    {
                        bool listening = watch.Listen(Wake);
                        Organizer.Scan(watch, clock.ElapsedMilliseconds, errors.Add);
                        if (watch.ScanError != null) watch.ResetListener();
                        if (watch.Entries.Values.Any(entry => entry.Pending)) retry = 1500;
                        else if ((!listening || watch.ScanError != null) && retry == 0) retry = 10000;
                    }
                });
                if (!quitting)
                    foreach (var message in errors) ReportError(message);
            }
            catch (Exception error)
            {
                if (!quitting) ReportError("Couldn't scan folders: " + error.Message);
                retry = 10000;
            }
            finally { scanning = false; }

            if (quitting) return;
            if (scanRequested || retry > 0)
            {
                timer.Interval = TimeSpan.FromMilliseconds(scanRequested ? 350 : retry);
                scanRequested = false;
                timer.Start();
            }
        }

        private void RefreshFolders()
        {
            var folderRows = Control<StackPanel>("FolderRows");
            folderRows.Children.Clear();
            foreach (var location in settings.Locations) folderRows.Children.Add(FolderRow(location));
            UpdateStatus();
        }

        private UIElement FolderRow(Location location)
        {
            var row = new DockPanel { LastChildFill = true };
            var toggle = new CheckBox
            {
                Style = (Style)window.FindResource("SwitchStyle"), IsChecked = location.Enabled,
                Margin = new Thickness(9, 0, 0, 0)
            };
            AutomationProperties.SetName(toggle, "Watch " + location.Name);
            toggle.Click += (sender, args) =>
            {
                location.Enabled = toggle.IsChecked == true;
                if (location.Enabled)
                    location.Watch = new Watch(location.Root);
                else
                {
                    location.Watch.Stop();
                    location.Watch = null;
                }
                Save();
                UpdateStatus();
                Scan(null, EventArgs.Empty);
            };
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle);

            if (location.Custom)
            {
                var remove = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 1), ToolTip = "Remove folder",
                    VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(remove, "Remove " + location.Name);
                remove.Click += (sender, args) =>
                {
                    if (location.Watch != null) location.Watch.Stop();
                    settings.Locations.Remove(location);
                    Save();
                    RefreshFolders();
                };
                DockPanel.SetDock(remove, Dock.Right);
                row.Children.Add(remove);
            }

            var icon = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M1,4 Q1,2 3,2 H7 L9,4 H17 Q19,4 19,6 V15 Q19,17 17,17 H3 Q1,17 1,15 Z"),
                Stroke = Brush(62), StrokeThickness = 1.4, Width = 21, Height = 19, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
            };
            row.Children.Add(icon);
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = location.Name, FontWeight = FontWeights.Bold, FontSize = 14,
                TextTrimming = TextTrimming.CharacterEllipsis });
            labels.Children.Add(new TextBlock { Text = location.Root, ToolTip = location.Root, Foreground = Brush(83),
                FontSize = 11, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(labels);
            return new Border { Child = row, Background = Brushes.White, CornerRadius = new CornerRadius(11),
                Padding = new Thickness(11, 7, 11, 7), Margin = new Thickness(0, 0, 0, 6), MinHeight = 51 };
        }

        private void UpdateStatus()
        {
            int count = settings.Locations.Count(item => item.Enabled);
            Control<TextBlock>("Status").Text = count == 0 ? "Inactive" : count == 1 ? "1 folder watched" : count + " folders watched";
            Control<Button>("SortExisting").IsEnabled = count > 0;
        }

        private void ReportError(string message)
        {
            lastError = message;
            if (window != null) Footer.Text = message;
        }

        private void RefreshUpdateButton()
        {
            if (window == null) return;
            var button = Control<Button>("CheckUpdates");
            button.IsEnabled = !updating;
            button.Content = availableUpdate == null ? "Check for updates" : "Install v" + availableUpdate.Version;
            button.Background = availableUpdate == null ? Brush(23) : Brushes.White;
            button.Foreground = availableUpdate == null ? Brushes.White : Brushes.Black;
        }

        private async void CheckUpdates(object sender, RoutedEventArgs args)
        {
            if (updating) return;
            var release = availableUpdate;
            updating = true;
            RefreshUpdateButton();
            try
            {
                if (release == null)
                {
                    Footer.Text = "Checking GitHub for updates…";
                    availableUpdate = await Task.Run(() => Updates.Latest());
                    if (window != null)
                        Footer.Text = availableUpdate == null ? "You're up to date." : "Rare Organizer v" + availableUpdate.Version + " is available.";
                }
                else
                {
                    Footer.Text = "Downloading and verifying the update…";
                    using (var package = await Task.Run(() => new Updates.Package(release)))
                    {
                        if (quitting) return;
                        package.Launch();
                        Quit();
                    }
                }
            }
            catch (Exception error)
            {
                if (!quitting) ReportError("Update failed: " + error.Message);
            }
            finally
            {
                updating = false;
                if (!quitting) RefreshUpdateButton();
            }
        }

        private static Brush Brush(byte level)
        {
            return new SolidColorBrush(Color.FromRgb(level, level, level));
        }

    }
}
