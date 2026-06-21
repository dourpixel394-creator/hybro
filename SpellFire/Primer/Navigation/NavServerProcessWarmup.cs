using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using SpellFire.Well.Util;

namespace SpellFire.Primer.Navigation
{
	/// <summary>
	/// Стартует процесс AmeisenNavigationServer при включённом <see cref="GlobalConfig.NavServerAutoStart"/> — до решения и до первого TCP.
	/// </summary>
	internal static class NavServerProcessWarmup
	{
		internal static string ResolveExecutablePath(GlobalConfig g)
		{
			if (g == null)
			{
				return null;
			}

			string exePath = g.NavServerExePath;
			if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
			{
				return exePath;
			}

			string baseDir = AppDomain.CurrentDomain.BaseDirectory;
			string[] localCandidates =
			{
				Path.Combine(baseDir, "AmeisenNavigationServer.exe"),
				Path.Combine(baseDir, "AmeisenNavigation.Server.exe"),
			};
			return localCandidates.FirstOrDefault(File.Exists) ?? exePath;
		}

		internal static void TryStartFromGlobalConfig(Action<string> log)
		{
			GlobalConfig g = SFConfig.Global;
			if (g == null || !g.NavServerAutoStart)
			{
				return;
			}

			string exe = ResolveExecutablePath(g);
			if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
			{
				log?.Invoke("nav warmup: exe not found (global.navServerExePath и exe рядом с Primer.exe)");
				return;
			}

			try
			{
				string processName = Path.GetFileNameWithoutExtension(exe);
				if (Process.GetProcessesByName(processName).Length > 0)
				{
					log?.Invoke($"nav warmup: already running ({processName})");
					return;
				}

				Process.Start(new ProcessStartInfo
				{
					FileName = exe,
					WorkingDirectory = Path.GetDirectoryName(exe) ?? ".",
					UseShellExecute = true,
					CreateNoWindow = false,
				});
				log?.Invoke($"nav warmup: started {exe}");
				Thread.Sleep(1200);
			}
			catch (Exception ex)
			{
				log?.Invoke($"nav warmup: failed {ex.Message}");
			}
		}
	}
}
