using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;

[assembly: AssemblyTitle("Rare Organizer")]
[assembly: AssemblyDescription("Sort new files automatically.")]
[assembly: AssemblyProduct("Rare Organizer")]
[assembly: AssemblyVersion("1.3.3.0")]
[assembly: AssemblyFileVersion("1.3.3.0")]

namespace RareOrganizer
{
    internal sealed class Program
    {
        private readonly Application app;
        private Window window;
        private readonly Settings settings;
        private string lastError;
        private Updates.Release availableUpdate;
        private bool updating;
        private bool quitting;
        private bool hadSettingsError;
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunName = "Rare Organizer";

        internal static void Run()
        {
            var program = new Program();
            program.CreateWindow();
            program.app.Run(program.window);
        }

        private Program()
        {
            app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            try { settings = Settings.Load(); }
            catch (Exception error)
            {
                settings = Settings.CreateDefault();
                hadSettingsError = true;
                ReportError("Couldn't load settings: " + error.Message);
            }

        }

        private void CreateWindow()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml"))
                window = (Window)XamlReader.Load(stream);
            app.MainWindow = window;
            ConfigureCaption();
            window.Closed += (sender, args) =>
            {
                quitting = true;
                window = null;
            };
            window.StateChanged += (sender, args) =>
            {
                if (window.WindowState == WindowState.Minimized && !updating) window.Close();
            };
            window.SourceInitialized += (sender, args) =>
            {
                IntPtr handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
                int dark = 1;
                if (DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, 19, ref dark, sizeof(int));
            };
            Control<Button>("AddFolder").Click += (sender, args) => AddFolder();
            Control<Button>("SortExisting").Click += (sender, args) => AskToSort();
            SetupSortQuestion();
            Control<Button>("CheckUpdates").Click += CheckUpdates;
            Control<TextBlock>("VersionLabel").Text = "Version " + Updates.CurrentVersion;
            var uninstall = Control<Button>("Uninstall");
            uninstall.IsEnabled = InstalledUninstaller() != null;
            uninstall.Click += (sender, args) => OpenUninstaller();
            var startup = Control<CheckBox>("Startup");
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey))
                startup.IsChecked = run != null && run.GetValue(RunName) != null;
            OnChange(startup, () => SetStartup(startup));

            RefreshFolders();
            if (lastError != null) Footer.Text = lastError;
            RefreshUpdateButton();
        }

        private void ConfigureCaption()
        {
            var chrome = new WindowChrome
            {
                CaptionHeight = 46,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(8),
                UseAeroCaptionButtons = false
            };
            WindowChrome.SetWindowChrome(window, chrome);
            WindowChrome.SetIsHitTestVisibleInChrome(Control<StackPanel>("WindowTools"), true);
            WindowChrome.SetIsHitTestVisibleInChrome(Control<StackPanel>("InfoTools"), true);
            var titleWindow = window;
            var maximize = Control<Button>("MaximizeWindow");
            Control<Button>("MinimizeWindow").Click += (sender, args) => SystemCommands.MinimizeWindow(titleWindow);
            Control<Button>("CloseWindow").Click += (sender, args) => SystemCommands.CloseWindow(titleWindow);
            maximize.Click += (sender, args) =>
            {
                if (titleWindow.WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(titleWindow);
                else SystemCommands.MaximizeWindow(titleWindow);
            };
            titleWindow.StateChanged += (sender, args) =>
            {
                bool restored = titleWindow.WindowState != WindowState.Maximized;
                maximize.Content = restored ? "\uE922" : "\uE923";
                maximize.ToolTip = restored ? "Maximize" : "Restore";
                AutomationProperties.SetName(maximize, maximize.ToolTip.ToString());
            };
            titleWindow.SourceInitialized += (sender, args) =>
            {
                var handle = new System.Windows.Interop.WindowInteropHelper(titleWindow).Handle;
                int corners = 2;
                if (DwmSetWindowAttribute(handle, 33, ref corners, sizeof(int)) < 0) return;
                chrome.GlassFrameThickness = new Thickness(1);
                int border = 0x00282828;
                DwmSetWindowAttribute(handle, 34, ref border, sizeof(int));
            };
        }

        [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private TextBlock Footer { get { return Control<TextBlock>("Footer"); } }

        private T Control<T>(string name) where T : class
        {
            return (T)window.FindName(name);
        }

        // Click is not raised when Narrator or another accessibility tool flips a switch.
        private static void OnChange(CheckBox box, Action changed)
        {
            bool handling = false;               // putting the switch back after an error is not a new change
            RoutedEventHandler handler = (sender, args) =>
            {
                if (handling) return;
                handling = true;
                try { changed(); }
                finally { handling = false; }
            };
            box.Checked += handler;
            box.Unchecked += handler;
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
            var added = new Location { Name = name, Root = root, Custom = true };
            settings.Locations.Add(added);
            if (!Save()) settings.Locations.Remove(added);
            RefreshFolders();
        }

        private void SetupSortQuestion()
        {
            var question = Control<Border>("SortQuestion");
            Control<Button>("ConfirmSort").Click += (sender, args) =>
            {
                CloseSortQuestion();
                QueueExisting();
            };
            Control<Button>("CancelSort").Click += (sender, args) => CloseSortQuestion();
            question.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key != Key.Escape) return;
                CloseSortQuestion();
                args.Handled = true;
            };
        }

        private void AskToSort()
        {
            var names = settings.Locations.Where(item => item.Enabled).Select(item => item.Name).ToList();
            if (names.Count == 0) return;
            Control<TextBlock>("SortQuestionText").Text =
                "Files already in these folders move into category subfolders: " + String.Join(", ", names) + ".";
            Control<Border>("SortQuestion").Visibility = Visibility.Visible;
            Control<Button>("CancelSort").Focus();       // Enter never moves files by accident
        }

        private void CloseSortQuestion()
        {
            Control<Border>("SortQuestion").Visibility = Visibility.Collapsed;
            Control<Button>("SortExisting").Focus();
        }

        private void QueueExisting()
        {
            Footer.Text = Worker.Send(Worker.SortExisting) ? "Existing files queued in the selected folders."
                : "The background organizer is unavailable.";
        }

        private bool Save()
        {
            try
            {
                if (hadSettingsError)
                {
                    settings.BackupUnreadableFile();
                    hadSettingsError = false;
                }
                settings.Save();
            }
            catch (Exception error)
            {
                ReportError("Couldn't save settings: " + error.Message);
                return false;
            }

            try
            {
                if (!Worker.Send(Worker.Reload)) StartWorker();
                lastError = null;
                Footer.Text = "Closing this window keeps sorting in the system tray.";
            }
            catch (Exception error)
            {
                ReportError("Settings saved. Couldn't start the background organizer: " + error.Message);
            }
            return true;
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
            OnChange(toggle, () =>
            {
                bool prior = location.Enabled;
                location.Enabled = toggle.IsChecked == true;
                if (!Save()) toggle.IsChecked = location.Enabled = prior;
                UpdateStatus();
            });
            DockPanel.SetDock(toggle, Dock.Right);
            row.Children.Add(toggle);

            if (location.Custom)
            {
                var remove = new Button { Content = "×", Padding = new Thickness(6, 0, 6, 1), ToolTip = "Remove folder",
                    VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(remove, "Remove " + location.Name);
                remove.Click += (sender, args) =>
                {
                    int index = settings.Locations.IndexOf(location);
                    settings.Locations.RemoveAt(index);
                    if (!Save()) settings.Locations.Insert(index, location);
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
            Control<Button>("Uninstall").IsEnabled = !updating && InstalledUninstaller() != null;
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
                    UpdateMessage("Checking GitHub for updates…");
                    availableUpdate = await Task.Run(() => Updates.Latest());
                    if (window != null)
                        UpdateMessage(availableUpdate == null ? "You're up to date." : "Rare Organizer v" + availableUpdate.Version + " is available.");
                }
                else
                {
                    UpdateMessage("Downloading and verifying the update…");
                    using (var package = await Task.Run(() => new Updates.Package(release)))
                    {
                        if (quitting) return;
                        Worker.StopForUpdate();
                        try { package.Launch(); }
                        catch
                        {
                            StartWorker();
                            throw;
                        }
                        window.Close();
                    }
                }
            }
            catch (Exception error)
            {
                if (!quitting) UpdateMessage("Update failed: " + error.Message);
            }
            finally
            {
                updating = false;
                if (!quitting) RefreshUpdateButton();
            }
        }

        private void UpdateMessage(string message)
        {
            var label = Control<TextBlock>("UpdateMessage");
            label.Text = message;
            label.Visibility = Visibility.Visible;
        }

        private static string InstalledUninstaller()
        {
            const string keyName = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\RareOrganizer";
            using (var key = Registry.CurrentUser.OpenSubKey(keyName))
            {
                string folder = key == null ? null : key.GetValue("InstallLocation") as string;
                string appFolder = Path.GetDirectoryName(Worker.Executable);
                if (String.IsNullOrWhiteSpace(folder) || !Settings.SamePath(folder, appFolder)) return null;
                string program = Path.Combine(appFolder, "RareUninstall.exe");
                return File.Exists(program) ? program : null;
            }
        }

        private void OpenUninstaller()
        {
            string program = InstalledUninstaller();
            if (program == null) return;
            try
            {
                using (var process = Process.Start(new ProcessStartInfo(program) { UseShellExecute = false }))
                    if (process == null) throw new IOException("Couldn't open the uninstaller.");
            }
            catch (Exception error)
            {
                if (!quitting) UpdateMessage("Couldn't open the uninstaller: " + error.Message);
            }
        }

        private static Brush Brush(byte level)
        {
            return new SolidColorBrush(Color.FromRgb(level, level, level));
        }

        private static void StartWorker()
        {
            using (Process.Start(new ProcessStartInfo(Worker.Executable, "--background") { UseShellExecute = false })) { }
        }

    }
}
