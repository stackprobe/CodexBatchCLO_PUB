using System;

namespace HLTStudio.JsSandbox
{
	internal sealed class Outcome
	{
		public string Status { get; set; }
		public int ExitCode { get; set; }
		public string Message { get; set; }
		public long ElapsedMilliseconds { get; set; }
		public string BrowserVersion { get; set; }
		public string RuntimeVersion { get; set; }
		public string Architecture { get; set; }
		public object Result { get; set; }
		public object Measurements { get; set; }

		internal static Outcome Failure(string status, string message)
		{
			int exitCode;
			switch (status)
			{
				case "javascript-error": exitCode = 3; break;
				case "timeout": exitCode = 4; break;
				case "memory-limit": exitCode = 5; break;
				case "output-limit": exitCode = 6; break;
				case "busy": exitCode = 7; break;
				default: exitCode = 2; break;
			}
			return new Outcome
			{
				Status = status,
				Message = message?.Substring(0, Math.Min(message.Length, 200)),
				ExitCode = exitCode,
			};
		}
	}
}
