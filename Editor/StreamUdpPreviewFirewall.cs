using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace QuestVision.StreamUdp.Editor
{
	/// Windows Firewall helper for the UDP stream preview window (idempotent — one rule name, dedupe on configure).
	public static class StreamUdpPreviewFirewall
	{
		public const string RuleDisplayName = "QuestVision UDP Stream Preview";

		public static bool IsSupported =>
			RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

		public enum FirewallStatus
		{
			Unknown,
			Unsupported,
			NotConfigured,
			Configured,
			Duplicates
		}

		public readonly struct StatusSnapshot
		{
			public FirewallStatus Status { get; }
			public int RuleCount { get; }
			public string Detail { get; }

			public StatusSnapshot(FirewallStatus status, int ruleCount, string detail)
			{
				Status = status;
				RuleCount = ruleCount;
				Detail = detail;
			}
		}

		public static StatusSnapshot QueryStatus(int listenPort, int discoveryPort)
		{
			if(!IsSupported)
				return new StatusSnapshot(FirewallStatus.Unsupported, 0, "Windows Firewall setup is only available on Windows.");

			if(!TryRunPowerShell(QueryScript(), out string output, out string error))
				return new StatusSnapshot(FirewallStatus.Unknown, 0, error ?? "Could not query firewall.");

			output = output?.Trim() ?? string.Empty;
			if(!int.TryParse(output, out int count) || count < 2)
				return new StatusSnapshot(
					FirewallStatus.NotConfigured,
					count,
					$"Firewall rules missing for TCP/UDP {FormatPortRange(listenPort, discoveryPort)}.");

			if(count == 2)
				return new StatusSnapshot(
					FirewallStatus.Configured,
					2,
					$"Inbound TCP/UDP {FormatPortRange(listenPort, discoveryPort)} allowed.");

			return new StatusSnapshot(
				FirewallStatus.Duplicates,
				count,
				$"{count} duplicate \"{RuleDisplayName}\" rules — click Configure once to fix.");
		}

		/// Removes all matching rules and creates exactly one. Skips UAC when a single rule already exists.
		public static bool TryConfigure(int listenPort, int discoveryPort, out string message)
		{
			if(!IsSupported)
			{
				message = "Windows Firewall setup is only available on Windows.";
				return false;
			}

			StatusSnapshot status = QueryStatus(listenPort, discoveryPort);
			if(status.Status == FirewallStatus.Configured)
			{
				message = status.Detail;
				return true;
			}

			if(!TryLaunchElevated(ConfigureScript(listenPort, discoveryPort), out string launchError))
			{
				message = launchError;
				return false;
			}

			message = status.Status == FirewallStatus.Duplicates
				? $"Requested admin approval to remove {status.RuleCount} duplicate rule(s) and recreate TCP {listenPort} + UDP {FormatPortRange(listenPort, discoveryPort)} rules. Accept UAC, then click Refresh."
				: $"Requested admin approval for inbound TCP {listenPort} + UDP {FormatPortRange(listenPort, discoveryPort)}. Accept UAC, then click Refresh.";
			return true;
		}

		static string FormatPortRange(int listenPort, int discoveryPort)
		{
			int lo = Math.Min(listenPort, discoveryPort);
			int hi = Math.Max(listenPort, discoveryPort);
			return lo == hi ? lo.ToString() : $"{lo}-{hi}";
		}

		static string QueryScript() =>
			$"(Get-NetFirewallRule -DisplayName '{RuleDisplayName}' -ErrorAction SilentlyContinue | Measure-Object).Count";

		static string ConfigureScript(int listenPort, int discoveryPort)
		{
			int lo = Math.Min(listenPort, discoveryPort);
			int hi = Math.Max(listenPort, discoveryPort);
			string portArg = lo == hi ? lo.ToString() : $"{lo}-{hi}";
			return $@"
Get-NetFirewallRule -DisplayName '{RuleDisplayName}' -ErrorAction SilentlyContinue | Remove-NetFirewallRule
New-NetFirewallRule -DisplayName '{RuleDisplayName}' -Direction Inbound -Protocol UDP -LocalPort {portArg} -Action Allow -Profile Any -Description 'QuestVision UDP stream preview (stream + discovery)'
New-NetFirewallRule -DisplayName '{RuleDisplayName}' -Direction Inbound -Protocol TCP -LocalPort {listenPort} -Action Allow -Profile Any -Description 'QuestVision TCP stream preview'
";
		}

		static bool TryRunPowerShell(string script, out string stdout, out string stderr)
		{
			stdout = null;
			stderr = null;
			try
			{
				using Process process = new()
				{
					StartInfo = new ProcessStartInfo
					{
						FileName = "powershell.exe",
						Arguments = $"-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"{EscapeForCommandLine(script)}\"",
						UseShellExecute = false,
						CreateNoWindow = true,
						RedirectStandardOutput = true,
						RedirectStandardError = true
					}
				};
				process.Start();
				stdout = process.StandardOutput.ReadToEnd();
				stderr = process.StandardError.ReadToEnd();
				process.WaitForExit(15000);
				if(process.ExitCode != 0 && !string.IsNullOrWhiteSpace(stderr))
					return false;
				return true;
			}
			catch(Exception ex)
			{
				stderr = ex.Message;
				return false;
			}
		}

		static bool TryLaunchElevated(string script, out string error)
		{
			error = null;
			try
			{
				ProcessStartInfo psi = new()
				{
					FileName = "powershell.exe",
					Arguments = $"-NoProfile -ExecutionPolicy Bypass -Command \"{EscapeForCommandLine(script)}\"",
					UseShellExecute = true,
					Verb = "runas",
					WindowStyle = ProcessWindowStyle.Hidden
				};
				Process.Start(psi);
				return true;
			}
			catch(System.ComponentModel.Win32Exception ex) when(ex.NativeErrorCode == 1223)
			{
				error = "UAC prompt was cancelled.";
				return false;
			}
			catch(Exception ex)
			{
				error = ex.Message;
				return false;
			}
		}

		static string EscapeForCommandLine(string script)
		{
			StringBuilder sb = new();
			foreach(char c in script.Replace("\r", "").Replace("\n", "; "))
			{
				if(c == '"')
					sb.Append('\\');
				sb.Append(c);
			}
			return sb.ToString();
		}
	}
}
