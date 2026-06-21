using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using EasyHook;
using SpellFire.Primer.Gui;
using SpellFire.Well.Controller;
using SpellFire.Primer.Solutions;
using SpellFire.Well.Util;

namespace SpellFire.Primer
{
	static class Primer
	{

		[STAThread]
		static void Main(string[] args)
		{
			try
			{
				if (args.Length == 1 && args[0] == "-c")
				{
					SystemWin32.AllocConsole();
				}

				RunGui();
			}
			catch (Exception ex)
			{
				try
				{
					File.WriteAllText(
						Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "startup-crash.log"),
						$"{DateTime.UtcNow:O}\r\n{ex}");
				}
				catch
				{
				}

				MessageBox.Show(
					$"Primer startup failed:\r\n{ex.GetType().Name}: {ex.Message}\r\n\r\nDetails written to startup-crash.log",
					"Primer",
					MessageBoxButtons.OK,
					MessageBoxIcon.Error);
			}
		}

		private static void RunGui()
		{
			Application.EnableVisualStyles();
			Application.SetCompatibleTextRenderingDefault(false);
			Application.Run(new MainForm());
		}
	}
}
