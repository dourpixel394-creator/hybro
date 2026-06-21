using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SpellFire.Primer.Solutions.WarlockServices;

namespace SpellFire.Primer.Solutions
{
	/// <summary>
	/// Структурированный лог для анализа обучения (бандит, ML-режимы, аномалии).
	/// Пишет learning_telemetry.jsonl в каталог logs/ или logs/&lt;sub&gt;/ (A/B).
	/// </summary>
	public static class LearningTelemetry
	{
		private static readonly object Sync = new object();
		private static string _path;
		private static string _sessionId;
		private static bool _initialized;
		private static string _lastInitError;

		/// <summary>Успешна ли инициализация; при false см. LastInitError и learning_telemetry_init_failed.txt в том же каталоге.</summary>
		public static bool IsReady => _initialized;

		/// <summary>Краткое сообщение об ошибке Init.</summary>
		public static string LastInitError => _lastInitError;

		/// <summary>Идентификатор сессии логов (совпадает с combat_events.jsonl при успешной инициализации).</summary>
		public static string SessionId => _sessionId ?? string.Empty;

		/// <param name="baseDirectory">BaseDirectory приложения (Primer.exe).</param>
		/// <param name="logsSubdirectory">Опционально: подпапка внутри logs/ (A/B), из config warlockCombatLearning.combatLogSubdirectory.</param>
		public static void Init(string baseDirectory, string logsSubdirectory = null)
		{
			_lastInitError = null;
			_initialized = false;
			try
			{
				_sessionId = Guid.NewGuid().ToString("N");
				var logsRoot = Path.Combine(baseDirectory, "logs");
				if (!string.IsNullOrEmpty(logsSubdirectory))
				{
					logsRoot = Path.Combine(logsRoot, logsSubdirectory);
				}

				_path = Path.Combine(logsRoot, "learning_telemetry.jsonl");
				var dir = Path.GetDirectoryName(_path);
				if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
				{
					Directory.CreateDirectory(dir);
				}

				_initialized = true;
				try
				{
					Log("session_start", o =>
					{
						o["sessionId"] = _sessionId;
						o["featureDim"] = CombatContextualBandit.FeatureDim;
						o["version"] = 1;
						if (!string.IsNullOrEmpty(logsSubdirectory))
						{
							o["logsSubdirectory"] = logsSubdirectory;
						}
					});
				}
				catch (Exception ex)
				{
					_initialized = false;
					_lastInitError = ex.Message;
					TryWriteInitFailedMarker(logsRoot, "session_start failed: " + ex);
				}
			}
			catch (Exception ex)
			{
				_initialized = false;
				_lastInitError = ex.Message;
				var logsRoot = Path.Combine(baseDirectory, "logs");
				if (!string.IsNullOrEmpty(logsSubdirectory))
				{
					logsRoot = Path.Combine(logsRoot, logsSubdirectory);
				}

				TryWriteInitFailedMarker(logsRoot, "init: " + ex);
			}
		}

		private static void TryWriteInitFailedMarker(string logsRoot, string detail)
		{
			try
			{
				if (!string.IsNullOrEmpty(logsRoot) && !Directory.Exists(logsRoot))
				{
					Directory.CreateDirectory(logsRoot);
				}

				var p = Path.Combine(logsRoot, "learning_telemetry_init_failed.txt");
				File.WriteAllText(
					p,
					$"ts={DateTime.UtcNow:O}{Environment.NewLine}detail={detail}{Environment.NewLine}lastError={_lastInitError}{Environment.NewLine}");
			}
			catch
			{
			}
		}

		public static void Log(string eventName, Action<JObject> enrich = null)
		{
			if (!_initialized || string.IsNullOrEmpty(_path))
			{
				return;
			}

			try
			{
				var o = new JObject
				{
					["ts"] = DateTime.UtcNow.ToString("o"),
					["sessionId"] = _sessionId,
					["event"] = eventName
				};
				enrich?.Invoke(o);
				var line = o.ToString(Formatting.None);
				lock (Sync)
				{
					File.AppendAllText(_path, line + Environment.NewLine);
				}
			}
			catch
			{
			}
		}

		public static void LogAnomaly(string kind, string detail = null, JObject data = null)
		{
			Log("anomaly", o =>
			{
				o["kind"] = kind;
				if (!string.IsNullOrEmpty(detail))
				{
					o["detail"] = detail;
				}

				if (data != null)
				{
					o["data"] = data;
				}
			});
		}
	}
}
