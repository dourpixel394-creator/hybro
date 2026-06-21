using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SpellFire.Primer.Navigation;
using SpellFire.Primer.Solutions;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Gui
{
	public partial class MainForm : Form
	{
		private const int HotkeyId = 0x5346;
		private const int WmHotkey = 0x0312;

		/// <summary>Правая панель: анимированный GIF (сначала этот путь, иначе Hatsune.gif рядом с exe).</summary>
		private static readonly string SideGifPreferredPath =
			Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Hatsune.gif");

		private readonly Launcher launcher;
		private readonly List<Keys> supportedHotkeys = new List<Keys>
		{
			Keys.F1, Keys.F2, Keys.F3, Keys.F4, Keys.F5, Keys.F6,
			Keys.F7, Keys.F8, Keys.F9, Keys.F10, Keys.F11, Keys.F12
		};

		private Keys selectedHotkey = Keys.F8;

		private Bitmap radarFrontBuffer;
		private Bitmap radarBackBuffer;

		public const string Version = "v1.0.1";

		public MainForm()
		{
			InitializeComponent();

			Text = $"SpellFire {Version}";

			radarFrontBuffer = new Bitmap(radarCanvas.Width, radarCanvas.Width);
			radarBackBuffer = new Bitmap(radarCanvas.Width, radarCanvas.Width);

			SFConfig config = LoadConfigOrDefault();

			launcher = new Launcher(this, Version);
			NavServerProcessWarmup.TryStartFromGlobalConfig(AppendPrimerStartupLog);

			listBoxSolutions.DataSource = new List<SolutionTypeEntry>(SolutionTypeEntry.GetSolutionTypes());
			comboBoxProcesses.DataSource = new List<ProcessEntry>(ProcessEntry.GetRunningWoWProcessess());
			comboBoxPresets.DataSource = new List<Preset>(config?.Presets ?? Array.Empty<Preset>());

			comboBoxHotkey.DataSource = supportedHotkeys;
			comboBoxHotkey.SelectedItem = selectedHotkey;
			RegisterSelectedHotkey();

			TryLoadSideGif();

			Shown += (_, __) => TryAutoStartFromCommandLine();
		}

		private void TryLoadSideGif()
		{
			string path = File.Exists(SideGifPreferredPath)
				? SideGifPreferredPath
				: Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Hatsune.gif");
			if (!File.Exists(path))
			{
				return;
			}

			try
			{
				pictureBoxSideGif.Image = Image.FromFile(path);
			}
			catch
			{
				// Нет прав / битый файл — панель остаётся пустой.
			}
		}

		/// <summary>
		/// Primer.exe -auto-nearest — первый процесс WoW + NearestTargetInteractSolution (навигация через Ameisen + mmaps из config).
		/// </summary>
		private void TryAutoStartFromCommandLine()
		{
			if (!Environment.GetCommandLineArgs().Any(a =>
				    string.Equals(a, "-auto-nearest", StringComparison.OrdinalIgnoreCase)))
			{
				return;
			}

			NavServerProcessWarmup.TryStartFromGlobalConfig(AppendPrimerStartupLog);

			comboBoxProcesses.DataSource = new List<ProcessEntry>(ProcessEntry.GetRunningWoWProcessess());
			var processes = (comboBoxProcesses.DataSource as IEnumerable<ProcessEntry>)?.ToList()
			                ?? new List<ProcessEntry>();
			if (processes.Count == 0)
			{
				PostInfo("Нет WoW в списке процессов — запустите клиент и нажмите Start / перезапустите с -auto-nearest.", Color.DarkOrange);
				return;
			}

			comboBoxProcesses.SelectedIndex = 0;
			var solutions = (listBoxSolutions.DataSource as IEnumerable<SolutionTypeEntry>)?.ToList()
			                ?? new List<SolutionTypeEntry>();
			var nearest = solutions.FirstOrDefault(s =>
				string.Equals(s.ToString(), "NearestTargetInteractSolution", StringComparison.Ordinal));
			if (nearest == null)
			{
				PostInfo("NearestTargetInteractSolution не найден в списке (whitelist SolutionTypeEntry).", Color.DarkRed);
				return;
			}

			listBoxSolutions.SelectedItem = nearest;
			var pEntry = comboBoxProcesses.SelectedItem as ProcessEntry;
			var solEntry = listBoxSolutions.SelectedItem as SolutionTypeEntry;
			Task.Run(() => launcher.AttachAndLaunch(pEntry, solEntry));
		}

		private static void AppendPrimerStartupLog(string message)
		{
			if (string.IsNullOrEmpty(message))
			{
				return;
			}

			try
			{
				string path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher-debug.log");
				File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
			}
			catch
			{
			}
		}

		private static SFConfig LoadConfigOrDefault()
		{
			GlobalConfig BuildDefaultGlobal()
			{
				return new GlobalConfig
				{
					DllName = "RandomDLL.dll",
					LuaPlugFunctionName = "myluacb",
					NavServerHost = "127.0.0.1",
					NavServerPort = 47110,
					NavServerAutoStart = false,
				};
			}

			try
			{
				var config = SFConfig.LoadConfig() ?? new SFConfig();
				config.Presets = config.Presets ?? Array.Empty<Preset>();
				SFConfig.Global = SFConfig.Global ?? BuildDefaultGlobal();
				if (string.IsNullOrWhiteSpace(SFConfig.Global.DllName))
				{
					SFConfig.Global.DllName = "RandomDLL.dll";
				}
				return config;
			}
			catch (Exception ex)
			{
				// Не роняем GUI из-за кривого config.json — даём запустить ручной режим.
				MessageBox.Show(
					$"Не удалось загрузить config.json:{Environment.NewLine}{ex.GetType().Name}: {ex.Message}{Environment.NewLine}{Environment.NewLine}GUI будет запущен с пустым списком пресетов.",
					"SpellFire",
					MessageBoxButtons.OK,
					MessageBoxIcon.Warning);
				SFConfig.Global = BuildDefaultGlobal();
				return new SFConfig { Presets = Array.Empty<Preset>() };
			}
		}

		public void PostInfo(string info, Color color)
		{
			Invoke(new Action(() =>
			{
				labelInfo.Text = info;
				labelInfo.ForeColor = color;
			}));
		}

		public void SetToggleButtonText(string text)
		{
			Invoke(new Action(() =>
			{
				buttonToggle.Enabled = true;
				buttonToggle.Text = text;
			}));
		}

		/* makes combo box readonly */
		private void comboBoxProcesses_KeyPress(object sender, KeyPressEventArgs e)
		{
			e.Handled = true;
		}

		private void buttonToggle_Click(object sender, EventArgs e)
		{
			ToggleBot();
		}

		private volatile bool toggling = false;

		private void ToggleBot()
		{
			if (toggling)
				return;

			toggling = true;

			try
			{
				if (launcher.IsSolutionRunning)
				{
					buttonToggle.Enabled = false;
					buttonToggle.Text = "Stopping...";
					Task.Run(() =>
					{
						try { launcher.TerminateRunningSolution(); }
						finally { toggling = false; }
					});
				}
				else
				{
					SolutionTypeEntry solEntry = listBoxSolutions.SelectedItem as SolutionTypeEntry;
					ProcessEntry pEntry = comboBoxProcesses.SelectedItem as ProcessEntry;

					if (solEntry == null || pEntry == null)
					{
						toggling = false;
						return;
					}

					buttonToggle.Enabled = false;
					buttonToggle.Text = "Starting...";
					Task.Run(() =>
					{
						try { launcher.AttachAndLaunch(pEntry, solEntry); }
						finally { toggling = false; }
					});
				}
			}
			catch
			{
				toggling = false;
			}
		}

		private void comboBoxHotkey_SelectedIndexChanged(object sender, EventArgs e)
		{
			if (comboBoxHotkey.SelectedItem is Keys hotkey)
			{
				selectedHotkey = hotkey;
				RegisterSelectedHotkey();
			}
		}

		private void RegisterSelectedHotkey()
		{
			NativeMethods.UnregisterHotKey(this.Handle, HotkeyId);
			if (!NativeMethods.RegisterHotKey(this.Handle, HotkeyId, 0, (uint)selectedHotkey))
			{
				PostInfo($"Cannot register hotkey {selectedHotkey}.", Color.DarkRed);
			}
		}

		protected override void OnFormClosed(FormClosedEventArgs e)
		{
			NativeMethods.UnregisterHotKey(this.Handle, HotkeyId);
			base.OnFormClosed(e);
		}

		protected override void WndProc(ref Message m)
		{
			if (m.Msg == WmHotkey && m.WParam.ToInt32() == HotkeyId)
			{
				ToggleBot();
				return;
			}

			base.WndProc(ref m);
		}

		private void buttonPreset_Click(object sender, EventArgs e)
		{
			Preset preset = comboBoxPresets.SelectedItem as Preset;

			Task.Run(() =>
			{
				if (ModifierKeys == Keys.Alt)
				{
					launcher.AttachPreset(preset);
				}
				else if (ModifierKeys == Keys.Control)
				{
					launcher.WarmupPreset(preset);
				}
				else
				{
					launcher.LaunchPreset(preset);
				}
			});
		}

		private void buttonRefresh_Click(object sender, EventArgs e)
		{
			comboBoxProcesses.DataSource = null;
			comboBoxProcesses.DataSource = new List<ProcessEntry>(ProcessEntry.GetRunningWoWProcessess());
		}

		private void buttonClearLogs_Click(object sender, EventArgs e)
		{
			if (MessageBox.Show(
					"Очистить runtime-логи (боевые, ML и debug) в папке Release?",
					"Очистка логов",
					MessageBoxButtons.YesNo,
					MessageBoxIcon.Question) != DialogResult.Yes)
			{
				return;
			}

			try
			{
				string baseDir = AppDomain.CurrentDomain.BaseDirectory;
				string logsDir = Path.Combine(baseDir, "logs");
				int deletedFiles = 0;
				int failedDeletes = 0;

				if (Directory.Exists(logsDir))
				{
					// Очищаем и корень logs, и все подпапки A/B (logs/<subdir>).
					deletedFiles += TryDeleteFilesRecursively(logsDir, ref failedDeletes);
				}

				// Служебные логи рядом с Primer.exe.
				deletedFiles += TryDeleteFile(Path.Combine(baseDir, "launcher-debug.log"), ref failedDeletes);
				deletedFiles += TryDeleteFile(Path.Combine(baseDir, "startup-crash.log"), ref failedDeletes);

				string summary = failedDeletes > 0
					? $"Логи очищены частично: удалено файлов {deletedFiles}, не удалось удалить {failedDeletes}."
					: $"Логи очищены: удалено файлов {deletedFiles}.";
				PostInfo(summary, failedDeletes > 0 ? Color.DarkOrange : Color.DarkGreen);
			}
			catch (Exception ex)
			{
				PostInfo($"Ошибка очистки логов: {ex.Message}", Color.DarkRed);
			}
		}

		private void radarCanvas_Paint(object sender, PaintEventArgs e)
		{
			e.Graphics.DrawImage(radarFrontBuffer, Point.Empty);
		}

		public Bitmap GetRadarBackBuffer()
		{
			return radarBackBuffer;
		}

		public void RadarSwapBuffers()
		{
			radarFrontBuffer = radarBackBuffer.Clone() as Bitmap;
			radarCanvas.Invalidate();
		}

		public RadarCanvas GetRadarCanvas()
		{
			return radarCanvas;
		}

		private static int TryDeleteFile(string path, ref int failedDeletes)
		{
			if (!File.Exists(path))
			{
				return 0;
			}

			try
			{
				File.Delete(path);
				return 1;
			}
			catch
			{
				failedDeletes++;
				return 0;
			}
		}

		private static int TryDeleteFilesRecursively(string rootDirectory, ref int failedDeletes)
		{
			int deletedFiles = 0;
			foreach (string file in Directory.EnumerateFiles(rootDirectory, "*", SearchOption.AllDirectories))
			{
				deletedFiles += TryDeleteFile(file, ref failedDeletes);
			}

			// Удаляем пустые подпапки снизу вверх, оставляя корневой logs/.
			var allDirectories = Directory.GetDirectories(rootDirectory, "*", SearchOption.AllDirectories);
			Array.Sort(allDirectories, (a, b) => b.Length.CompareTo(a.Length));
			foreach (string dir in allDirectories)
			{
				try
				{
					if (!Directory.EnumerateFileSystemEntries(dir).Any())
					{
						Directory.Delete(dir, false);
					}
				}
				catch
				{
					// Папка может быть занята, пропускаем без падения GUI.
				}
			}

			return deletedFiles;
		}

		private static class NativeMethods
		{
			[DllImport("user32.dll", SetLastError = true)]
			public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

			[DllImport("user32.dll", SetLastError = true)]
			public static extern bool UnregisterHotKey(IntPtr hWnd, int id);
		}
	}
}
