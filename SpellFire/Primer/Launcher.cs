using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SpellFire.Primer.Gui;
using SpellFire.Primer.Solutions;
using SpellFire.Well.Util;

namespace SpellFire.Primer
{
	public class Launcher
	{
		private static readonly string LoginLuaScript = Encoding.UTF8.GetString(File.ReadAllBytes("Scripts/Login.lua"));
		private static readonly string LauncherDebugLogPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "launcher-debug.log");

		private readonly string version;
		private MainForm mainForm;

		private Solution mainSolution;
		private Task solutionTask;
		private Task radarTask;

		private readonly List<Client> injectedClients;

		public bool IsSolutionRunning => mainSolution != null && mainSolution.Active;

		public Launcher(MainForm mainForm, string version)
		{
			this.version = version ?? "v?.?.?";
			Console.WriteLine($"[Launcher] SpellFire Primer {this.version}");

			if (SFConfig.Global == null)
			{
				throw new InvalidOperationException("Config load failed: global section is missing.");
			}

			if (string.IsNullOrWhiteSpace(SFConfig.Global.DllName))
			{
				throw new InvalidOperationException("Config error: global.dllName is empty.");
			}

			/* automatically rename injection dll */
			var baseDir = AppDomain.CurrentDomain.BaseDirectory;
			var sourceWellDll = Path.Combine(baseDir, "Well.dll");
			var targetInjectDll = Path.Combine(baseDir, SFConfig.Global.DllName);
			File.Copy(sourceWellDll, targetInjectDll, true);
			WriteLauncherDebug($"Launcher ctor: dllName={SFConfig.Global?.DllName ?? "null"}");

			// v18: crash-логирование для ERROR #132
			AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
			{
				string crashLog = Path.Combine(baseDir, "crash.log");
				File.AppendAllText(crashLog,
					$"[{DateTime.UtcNow:O}] UnhandledException: {(e.ExceptionObject as Exception)?.ToString() ?? e.ExceptionObject?.ToString()}{Environment.NewLine}");
			};
			Application.ThreadException += (sender, e) =>
			{
				string crashLog = Path.Combine(baseDir, "crash.log");
				File.AppendAllText(crashLog,
					$"[{DateTime.UtcNow:O}] ThreadException: {e.Exception}{Environment.NewLine}");
			};

			injectedClients = new List<Client>();
			this.mainForm = mainForm;
		}

		public void AttachAndLaunch(ProcessEntry processEntry, SolutionTypeEntry solutionTypeEntry)
		{
			WriteLauncherDebug($"AttachAndLaunch: process={(processEntry == null ? "null" : processEntry.ToString())}, solution={(solutionTypeEntry == null ? "null" : solutionTypeEntry.ToString())}");
			try
			{
				if (solutionTypeEntry == null)
				{
					WriteLauncherDebug("AttachAndLaunch aborted: solutionTypeEntry == null");
					MessageBox.Show("Select solution to run.");
					return;
				}

			if (mainSolution != null)
			{
				WriteLauncherDebug("AttachAndLaunch: mainSolution already active -> skip (no-op)");
				return;
			}

				if (processEntry == null)
				{
					WriteLauncherDebug("AttachAndLaunch aborted: processEntry == null");
					MessageBox.Show("No WoW process selected.");
					return;
				}

				mainForm.PostInfo("Launching...", Color.Gold);

				var proc = processEntry.GetProcess();
				WriteLauncherDebug($"AttachAndLaunch: processEntry.GetProcess() -> {(proc == null ? "null" : proc.Id.ToString())}");
				Client clientToRun = AttachToProcess(proc, null);
				WriteLauncherDebug($"AttachAndLaunch: attached client processId={clientToRun?.Process?.Id}");

				RunSolution(solutionTypeEntry.GetSolutionType(), clientToRun);
			}
			catch (Exception ex)
			{
				WriteLauncherDebug($"AttachAndLaunch exception: {ex}");
				mainForm.PostInfo($"Launch failed: {ex.GetType().Name}: {ex.Message}", Color.DarkRed);
				var hint = BuildInjectionLaunchFailureHint(ex);
				MessageBox.Show(
					string.IsNullOrEmpty(hint)
						? $"AttachAndLaunch failed:\n{ex.GetType().Name}: {ex.Message}"
						: $"AttachAndLaunch failed:\n{ex.GetType().Name}: {ex.Message}\n\n{hint}",
					"Primer",
					MessageBoxButtons.OK,
					MessageBoxIcon.Error);
			}
		}

		/// <summary>Клиент для выбранного WoW: уже инжектированный или новый attach (без запуска основного Solution).</summary>
		public Client TryGetOrAttachClient(Process process)
		{
			if (process == null || process.HasExited)
			{
				return null;
			}

			var existing = injectedClients.FirstOrDefault(c => c.Process != null && c.Process.Id == process.Id);
			if (existing != null)
			{
				return existing;
			}

			try
			{
				return AttachToProcess(process, null);
			}
			catch (Exception ex)
			{
				WriteLauncherDebug($"TryGetOrAttachClient failed: {ex}");
				return null;
			}
		}

		private Client AttachToProcess(Process process, ClientLaunchSettings settings)
		{
			if (process == null)
			{
				throw new ArgumentNullException(nameof(process), "WoW process is null in AttachToProcess.");
			}

			WriteLauncherDebug($"AttachToProcess: processId={process.Id}, hasExited={process.HasExited}");
			var injectedClient = injectedClients.FirstOrDefault(client => client.Process.Id == process.Id);
			if (injectedClient == null)
			{
				WriteLauncherDebug($"AttachToProcess: creating new Client for processId={process.Id}");
				injectedClient = new Client(process, settings);
				injectedClients.Add(injectedClient);
				process.Exited += (sender, args) => injectedClients.Remove(injectedClient);
			}
			else
			{
				WriteLauncherDebug($"AttachToProcess: reusing existing Client for processId={process.Id}");
			}

			return injectedClient;
		}

		internal void AttachPreset(Preset preset)
		{
			if ( ! preset.Clients.Any())
			{
				MessageBox.Show("No clients specified in preset.");
				return;
			}

			var notInjectedWowProcessess =
				ProcessEntry.GetRunningWoWProcessess()
				.Where(procEntry => ! injectedClients.Any(injectedClient => injectedClient.Process == procEntry.GetProcess()))
				.Select(procEntry => procEntry.GetProcess());

			var clientsToRun = new List<Client>();
			foreach (var process in notInjectedWowProcessess)
			{
				var client = AttachToProcess(process, null);

				/* match process to preset config by character name */
				if (client.IsInWorld() && client.GetObjectMgrAndPlayer())
				{
					string name = client.ControlInterface.remoteControl.GetUnitName(client.Player.GetAddress());

					client.LaunchSettings = preset.Clients.FirstOrDefault(settings => settings.Character == name);


					clientsToRun.Add(client);
				}
			}


			Console.WriteLine($"Matched {clientsToRun.Count} clients.");
			if ( ! clientsToRun.Any())
			{
				return;
			}

			var orderedClientsToRun = clientsToRun.OrderBy(client => Array.IndexOf(preset.Clients, client.LaunchSettings));

			string solutionName = preset.Clients[0].Solution;
			if (!String.IsNullOrEmpty(solutionName))
			{
				var solutionType = Type.GetType(solutionName);
				if (solutionType == null)
				{
					mainForm.PostInfo($"Solution type not found: {solutionName}", Color.DarkRed);
					MessageBox.Show($"Solution type not found:\n{solutionName}\n\nUse full type name, e.g.\nSpellFire.Primer.Solutions.NearestTargetInteractSolution");
					return;
				}

				RunSolution(solutionType,
					orderedClientsToRun.Count() == 1 ? (object)orderedClientsToRun.First() : orderedClientsToRun);
			}
		}

		public void WarmupPreset(Preset preset)
		{
			if ( ! preset.Clients.Any())
			{
				MessageBox.Show("No clients specified in preset.");
				return;
			}

			var launchTasks = new List<Task>();
			var clientsToRun = new List<Client>();
			/* take 2nd client preset */
			File.Copy(preset.Clients[1].GameConfig, SFConfig.Global.WowDir + @"\WTF\Config.wtf", true);

			foreach (ClientLaunchSettings settings in preset.Clients)
			{
				Process process = Process.Start(SFConfig.Global.WowDir + @"\Wow.exe");

				launchTasks.Add(Task.Run((() =>
				{
					if (process.WaitForInputIdle())
					{
						Thread.Sleep(1500);
						var client = AttachToProcess(process, settings);
						clientsToRun.Add(client);

						Launcher.LoginClient(client, settings.Login, settings.Password, settings.Character);
					}
				})));
				Thread.Sleep(1000);
			}

			foreach (var task in launchTasks)
			{
				task.Wait();
			}

			var orderedClientsToRun = clientsToRun.OrderBy(client => Array.IndexOf(preset.Clients, client.LaunchSettings));

			string solutionName = preset.Clients[0].Solution;
			if (!String.IsNullOrEmpty(solutionName))
			{
				var solutionType = Type.GetType(solutionName);
				if (solutionType == null)
				{
					mainForm.PostInfo($"Solution type not found: {solutionName}", Color.DarkRed);
					MessageBox.Show($"Solution type not found:\n{solutionName}\n\nUse full type name, e.g.\nSpellFire.Primer.Solutions.NearestTargetInteractSolution");
					return;
				}

				RunSolution(solutionType,
					orderedClientsToRun.Count() == 1 ? (object)orderedClientsToRun.First() : orderedClientsToRun);
			}
		}

		public void LaunchPreset(Preset preset)
		{
			if (preset == null)
			{
				MessageBox.Show("No preset selected.");
				return;
			}

			var clientsToRun = new List<Client>();
			if (preset.Clients.Length > 0)
			{
				foreach (ClientLaunchSettings settings in preset.Clients)
				{
					Client client = LaunchClient(settings);
					clientsToRun.Add(client);
				}
			}
			else
			{
				MessageBox.Show("No clients specified in preset.");
				return;
			}

			string solutionName = preset.Clients[0].Solution;
			if ( ! String.IsNullOrEmpty(solutionName))
			{
				var solutionType = Type.GetType(solutionName);
				if (solutionType == null)
				{
					mainForm.PostInfo($"Solution type not found: {solutionName}", Color.DarkRed);
					MessageBox.Show($"Solution type not found:\n{solutionName}\n\nUse full type name, e.g.\nSpellFire.Primer.Solutions.NearestTargetInteractSolution");
					return;
				}

				RunSolution(solutionType,
					clientsToRun.Count() == 1 ? (object)clientsToRun[0] : clientsToRun);
			}
		}

		private Client LaunchClient(ClientLaunchSettings settings)
		{
			File.Copy(settings.GameConfig, SFConfig.Global.WowDir + @"\WTF\Config.wtf", true);

			Process process = Process.Start(SFConfig.Global.WowDir + @"\Wow.exe");

			if (process.WaitForInputIdle())
			{
				Thread.Sleep(1500);
				Client client = AttachToProcess(process, settings);

				Launcher.LoginClient(client, settings.Login, settings.Password, settings.Character);

				return client;
			}

			return null;
		}

		private static void LoginClient(Client client, string username, string password, string loginCharacter)
		{
			string loginScriptFmt = String.Format(LoginLuaScript, username, password, loginCharacter);

			if (loginCharacter == null)
			{
				client.ControlInterface.remoteControl.FrameScript__Execute(loginScriptFmt, 0, 0);
			}
			else
			{
				while (!client.IsInWorld())
				{
					client.RefreshLastHardwareEvent();
					client.ControlInterface.remoteControl.FrameScript__Execute(loginScriptFmt, 0, 0);
					System.Threading.Thread.Sleep(1000);
				}
			}
		}

		private void RunSolution(Type solutionType, object solutionArg)
		{
			if (solutionType == null)
			{
				WriteLauncherDebug("RunSolution aborted: solutionType == null");
				mainForm.PostInfo("Solution type is null (check preset config).", Color.DarkRed);
				MessageBox.Show("Solution type is null.\nCheck preset 'solution' value in config.json.");
				return;
			}

			/* for multibox solutions extract wrapping solution */
			if (solutionType.IsNested)
			{
				solutionType = solutionType.DeclaringType;
			}

			try
			{
				WriteLauncherDebug($"RunSolution creating instance: {solutionType.FullName}");
				mainSolution = Activator.CreateInstance(solutionType, solutionArg) as Solution;
				WriteLauncherDebug($"RunSolution created: {(mainSolution == null ? "null" : mainSolution.GetType().FullName)}, Active={mainSolution?.Active}");

				if (mainSolution == null || !mainSolution.Active)
				{
					WriteLauncherDebug("RunSolution: solution is null or inactive after construction, aborting.");
					mainForm.PostInfo($"Solution not active (null or init failed).", Color.DarkRed);
					mainForm.SetToggleButtonText("Start");
					mainSolution = null;
					return;
				}

				mainForm.PostInfo($"Running solution {solutionType.Name}", Color.Green);
				mainForm.SetToggleButtonText("Stop");

				solutionTask = Task.Run((() =>
				{
					try
					{
						while (mainSolution != null && mainSolution.Active)
						{
							mainSolution.Tick();
						}
					}
					catch (Exception ex)
					{
						Console.WriteLine(ex);
						WriteLauncherDebug($"solutionTask exception: {ex}");
						mainForm.PostInfo($"Solution runtime failed: {ex.GetType().Name}: {ex.Message}", Color.DarkRed);
						MessageBox.Show(
							$"Solution runtime failed:\n{ex.GetType().Name}: {ex.Message}",
							"Primer",
							MessageBoxButtons.OK,
							MessageBoxIcon.Error);
					}
					finally
					{
						try
						{
							mainSolution?.Dispose();
						}
						catch
						{
						}

						mainForm.PostInfo($"Solution {mainSolution?.GetType().Name ?? "Unknown"} stopped.", Color.DarkRed);
						mainForm.SetToggleButtonText("Start");
					}
				}));

				radarTask = Task.Run((() =>
				{
					try
					{
						while (mainSolution != null && mainSolution.Active)
						{
							mainSolution.RenderRadar(mainForm.GetRadarCanvas(), mainForm.GetRadarBackBuffer());
							mainForm.RadarSwapBuffers();
						}
					}
					catch (Exception ex)
					{
						Console.WriteLine(ex);
						WriteLauncherDebug($"radarTask exception: {ex}");
						mainForm.PostInfo($"Radar failed: {ex.GetType().Name}: {ex.Message}", Color.DarkRed);
					}
				}));
			}
			catch (Exception e)
			{
				Console.WriteLine(e);
				WriteLauncherDebug($"RunSolution start exception: {e}");
				mainForm.PostInfo($"Solution start failed: {e.GetType().Name}: {e.Message}", Color.DarkRed);
				MessageBox.Show($"Solution start failed:\n{e.GetType().Name}: {e.Message}");
			}
		}

		private static void WriteLauncherDebug(string message)
		{
			try
			{
				File.AppendAllText(LauncherDebugLogPath, $"{DateTime.UtcNow:O} {message}{Environment.NewLine}");
			}
			catch
			{
			}
		}

		/// <summary>
		/// EasyHook часто бросает OutOfMemoryException при отказе VirtualAllocEx в целевом процессе (не только «закончилась RAM»).
		/// </summary>
		private static string BuildInjectionLaunchFailureHint(Exception ex)
		{
			if (ex == null)
			{
				return null;
			}

			var msg = ex.Message ?? string.Empty;
			bool looksLikeRemoteAlloc =
				ex is OutOfMemoryException
				|| msg.IndexOf("STATUS_NO_MEMORY", StringComparison.OrdinalIgnoreCase) >= 0
				|| msg.IndexOf("allocate memory in target", StringComparison.OrdinalIgnoreCase) >= 0;

			if (!looksLikeRemoteAlloc)
			{
				return null;
			}

			return "Подсказки (инжект в Wow.exe):\n"
				+ "— Запустите Primer и WoW с одинаковыми правами (оба «от имени администратора» или оба без).\n"
				+ "— Полностью закройте WoW и запустите снова (у 32-bit клиента может кончиться адресное пространство).\n"
				+ "— Отключите часть аддонов / overlay (Discord, GeForce Experience и т.п.).\n"
				+ "— Антивирус: исключите папку с Primer.exe и Well.dll.\n"
				+ "— Убедитесь, что в списке выбран именно ваш 3.3.5 Wow.exe (x86), а не другой лаунчер/клиент.";
		}

		public void TerminateRunningSolution()
		{
			if (mainSolution == null)
			{
				return;
			}

			try
			{
				mainSolution.Stop();
			}
			catch (Exception ex)
			{
				WriteLauncherDebug($"TerminateRunningSolution: stop failed: {ex}");
			}

			WaitTaskSafely(solutionTask, "solutionTask");
			WaitTaskSafely(radarTask, "radarTask");

			solutionTask = null;
			radarTask = null;
			mainSolution = null;
		}

		private void WaitTaskSafely(Task task, string taskName, TimeSpan? timeout = null)
		{
			if (task == null)
			{
				return;
			}

			TimeSpan waitFor = timeout ?? TimeSpan.FromSeconds(8);

			try
			{
				if (!task.Wait(waitFor))
				{
					WriteLauncherDebug($"WaitTaskSafely: {taskName} wait timeout.");
				}
			}
			catch (AggregateException ex)
			{
				WriteLauncherDebug($"TerminateRunningSolution: {taskName} wait failed: {ex.Flatten()}");
			}
			catch (Exception ex)
			{
				WriteLauncherDebug($"TerminateRunningSolution: {taskName} unexpected wait error: {ex}");
			}
		}
	}
}
