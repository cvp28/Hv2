using System.Runtime.InteropServices;
using System.Diagnostics;
using System.ComponentModel;

namespace Hv2.Input;

public enum VTMouseTracking
{
	None,
	Buttons,
	Drag,
	AllMotion
}

public sealed class VTTerminalOptions
{
	public VTMouseTracking MouseTracking { get; init; } = VTMouseTracking.AllMotion;

	public bool BracketedPaste { get; init; } = true;

	public bool FocusReporting { get; init; } = true;
}

/// <summary>
/// Owns terminal configuration for one interactive TUI session.
///
/// Contract:
/// - The application exclusively owns terminal input during the session.
/// - Standard input and output refer to the same interactive terminal.
/// - Do not use Console.ReadKey/ReadLine or another input reader concurrently.
/// - Stop all reads before disposing this object.
/// - Do not launch another interactive terminal application without first
///   disposing this session.
/// - Emulator mouse/focus/paste modes must be disabled on entry. This class
///   establishes and restores that baseline; it does not query their prior
///   states.
///
/// This class is not thread-safe except for idempotent Dispose.
/// </summary>
public sealed partial class VTTerminalSession : IDisposable
{
	private const string Esc = "\u001b";

	private static int s_activeSession;

	private readonly object _disposeLock = new();
	private readonly VTTerminalOptions _options;

	private readonly List<Exception> _restorationErrors = new();
	private readonly IReadOnlyList<Exception> _restorationErrorsView;

	private IntPtr _windowsInput;
	private IntPtr _windowsOutput;

	private bool _disposed;
	private bool _ownsSessionSlot;
	private bool _exitHandlerRegistered;
	private bool _emulatorModesTouched;

	private uint _savedInputMode;
	private uint _savedOutputMode;
	private uint _savedInputCodePage;

	private bool _inputModeTouched;
	private bool _outputModeTouched;
	private bool _inputCodePageTouched;

	private string _sttyPath;
	private string _savedUnixSettings;
	private bool _unixSettingsTouched;

	/// <summary>
	/// Cleanup errors recorded by Dispose. Dispose itself does not throw,
	/// so cleanup cannot replace an exception from the application.
	///
	/// Inspect this collection after disposal if restoration failures
	/// need to be logged.
	/// </summary>
	public IReadOnlyList<Exception> RestorationErrors => _restorationErrorsView;

	private VTTerminalSession(VTTerminalOptions options)
	{
		_options = options;
		_restorationErrorsView = _restorationErrors.AsReadOnly();
	}

	public static VTTerminalSession Open(VTTerminalOptions options = null)
	{
		options ??= new VTTerminalOptions();

		//	if (!Enum.IsDefined(options.MouseTracking))
		//		throw new ArgumentOutOfRangeException(nameof(options));

		// Validate before reserving the process-wide session slot.
		var session = new VTTerminalSession(options);

		if (Interlocked.CompareExchange(
				ref s_activeSession, 1, 0) != 0)
		{
			throw new InvalidOperationException(
				"A VT terminal session is already active in this process.");
		}

		session._ownsSessionSlot = true;

		try
		{
			session.Initialize();
			return session;
		}
		catch (Exception initializationError)
		{
			session.Dispose();

			if (session._restorationErrors.Count != 0)
			{
				var errors = new List<Exception>
				{
					initializationError
				};

				errors.AddRange(session._restorationErrors);

				throw new AggregateException(
					"Terminal initialization failed and rollback " +
					"also encountered errors.",
					errors);
			}

			throw;
		}
	}

	private void Initialize()
	{
		if (Console.IsInputRedirected || Console.IsOutputRedirected)
		{
			throw new InvalidOperationException(
				"VTTerminalSession requires interactive standard " +
				"input and output. Redirection is not supported.");
		}

		if (OperatingSystem.IsWindows())
		{
			InitializeWindows();
		}
		else if (OperatingSystem.IsLinux() ||
				 OperatingSystem.IsMacOS())
		{
			InitializeUnix();
		}
		else
		{
			throw new PlatformNotSupportedException(
				"Supported operating systems are Windows, Linux, and macOS.");
		}

		// Register before enabling emulator modes so a subsequent
		// initialization failure can unregister during rollback.
		AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
		_exitHandlerRegistered = true;

		// Mark first: a failed write may still have partially succeeded.
		_emulatorModesTouched = true;
		WriteControl(BuildEnableSequence());
	}

	private void InitializeWindows()
	{
		_windowsInput = Console.OpenStandardInputHandle().DangerousGetHandle();//Native.GetStdHandle(Native.STD_INPUT_HANDLE);
		_windowsOutput = Console.OpenStandardOutputHandle().DangerousGetHandle();//Native.GetStdHandle(Native.STD_OUTPUT_HANDLE);

		//	CheckWindowsHandle(_windowsInput, "standard input");
		//	CheckWindowsHandle(_windowsOutput, "standard output");

		CheckWindows(Native.GetConsoleMode(_windowsInput, out _savedInputMode), "GetConsoleMode(input)");
		CheckWindows(Native.GetConsoleMode(_windowsOutput, out _savedOutputMode), "GetConsoleMode(output)");

		uint inputMode = _savedInputMode;

		inputMode &= ~(
			Native.ENABLE_PROCESSED_INPUT |
			Native.ENABLE_LINE_INPUT |
			Native.ENABLE_ECHO_INPUT |
			Native.ENABLE_QUICK_EDIT_MODE |
			Native.ENABLE_WINDOW_INPUT |
			Native.ENABLE_MOUSE_INPUT);

		inputMode |=
			Native.ENABLE_EXTENDED_FLAGS |
			Native.ENABLE_VIRTUAL_TERMINAL_INPUT;

		CheckWindows(Native.SetConsoleMode(_windowsInput, inputMode), "SetConsoleMode(input)");
		_inputModeTouched = true;

		uint outputMode =
			_savedOutputMode |
			Native.ENABLE_PROCESSED_OUTPUT |
			Native.ENABLE_VIRTUAL_TERMINAL_PROCESSING;

		CheckWindows(Native.SetConsoleMode(_windowsOutput, outputMode), "SetConsoleMode(output)");
		_outputModeTouched = true;
	}

	private void InitializeUnix()
	{
		if (Native.isatty(0) != 1 || Native.isatty(1) != 1)
		{
			throw new InvalidOperationException(
				"Standard input and output must both be terminals.");
		}

		int terminalProcessGroup = Native.tcgetpgrp(0);

		if (terminalProcessGroup < 0)
		{
			throw new IOException(
				"Cannot determine the terminal foreground process group.",
				new Win32Exception(Marshal.GetLastPInvokeError()));
		}

		if (terminalProcessGroup != Native.getpgrp())
		{
			throw new InvalidOperationException(
				"The application must be in the terminal's " +
				"foreground process group.");
		}

		string term = Environment.GetEnvironmentVariable("TERM");

		if (string.IsNullOrWhiteSpace(term) ||
			string.Equals(term, "dumb",
						  StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException(
				"TERM must identify a VT-compatible terminal.");
		}

		_sttyPath = FindStty();

		_savedUnixSettings = RunStty("-g").Trim();

		if (_savedUnixSettings.Length == 0)
		{
			throw new IOException(
				"stty returned an empty terminal-settings snapshot.");
		}

		_unixSettingsTouched = true;

		// Raw input, no echo, blocking reads.
		// Re-enable output post-processing so ordinary WriteLine
		// output retains normal newline behavior.
		RunStty(
			"raw",
			"-echo",
			"min", "1",
			"time", "0",
			"opost",
			"onlcr");
	}

	public string BuildEnableSequence()
	{
		// Establish a known baseline for the modes this class owns.
		string sequence = BuildDisableSequence();

		if (_options.BracketedPaste)
			sequence += Esc + "[?2004h";

		if (_options.FocusReporting)
			sequence += Esc + "[?1004h";

		if (_options.MouseTracking != VTMouseTracking.None)
		{
			sequence += Esc + "[?1006h";

			sequence += _options.MouseTracking switch
			{
				VTMouseTracking.Buttons => Esc + "[?1000h",
				VTMouseTracking.Drag => Esc + "[?1002h",
				VTMouseTracking.AllMotion => Esc + "[?1003h",
				_ => throw new InvalidOperationException()
			};
		}

		return sequence;
	}

	public static string BuildEnableSequenceFull()
	{
		// Establish a known baseline for the modes this class owns.
		string sequence = BuildDisableSequence();

		sequence += Esc + "[?2004h";
		sequence += Esc + "[?1004h";
		sequence += Esc + "[?1006h";
		sequence += Esc + "[?1003h";

		return sequence;
	}

	private static string BuildDisableSequence()
		=> Esc + "[?1000l"
		 + Esc + "[?1002l"
		 + Esc + "[?1003l"
		 + Esc + "[?1006l"
		 + Esc + "[?1004l"
		 + Esc + "[?2004l";

	private void WriteControl(string sequence)
	{
		// All sequences emitted by this class are ASCII.
		byte[] bytes = System.Text.Encoding.ASCII.GetBytes(sequence);

		var Out = Console.OpenStandardOutput();

		// Preserve ordering relative to prior Console.Write calls.
		Out.Flush();
		Out.Write(bytes, 0, bytes.Length);
		Out.Flush();
	}

	private static string FindStty()
	{
		// Do not resolve executable names through an untrusted PATH.
		foreach (string path in new[]
				 {
					 "/bin/stty",
					 "/usr/bin/stty"
				 })
		{
			if (File.Exists(path))
				return path;
		}

		throw new PlatformNotSupportedException(
			"This Unix backend requires /bin/stty or /usr/bin/stty.");
	}

	private string RunStty(params string[] arguments)
	{
		if (_sttyPath is null)
			throw new InvalidOperationException(
				"stty has not been located.");

		var startInfo = new ProcessStartInfo
		{
			FileName = _sttyPath,
			UseShellExecute = false,

			// stty operates on the inherited terminal stdin.
			RedirectStandardInput = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};

		foreach (string argument in arguments)
			startInfo.ArgumentList.Add(argument);

		using var process = new Process
		{
			StartInfo = startInfo
		};

		if (!process.Start())
			throw new IOException("Could not start stty.");

		// Drain both pipes concurrently to avoid pipe-buffer deadlock.
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();

		if (!process.WaitForExit(5000))
		{
			try
			{
				process.Kill(entireProcessTree: true);
			}
			catch
			{
				// Preserve the timeout as the primary failure.
			}

			throw new TimeoutException(
				"stty did not complete within its execution limit.");
		}

		string output = stdout.GetAwaiter().GetResult();
		string error = stderr.GetAwaiter().GetResult();

		if (process.ExitCode != 0)
		{
			throw new IOException(
				$"stty failed with exit code {process.ExitCode}: " +
				error.Trim());
		}

		return output;
	}

	public void Dispose()
	{
		lock (_disposeLock)
		{
			if (_disposed)
				return;

			_disposed = true;

			try
			{
				if (_exitHandlerRegistered)
				{
					Attempt(() =>
						AppDomain.CurrentDomain.ProcessExit -=
							OnProcessExit);

					_exitHandlerRegistered = false;
				}

				// Restore emulator modes while VT output is still enabled.
				if (_emulatorModesTouched)
				{
					Attempt(() =>
						WriteControl(BuildDisableSequence()));

					_emulatorModesTouched = false;
				}

				if (_unixSettingsTouched &&
					_savedUnixSettings is not null)
				{
					Attempt(() => RunStty(_savedUnixSettings));
					_unixSettingsTouched = false;
				}

				if (_inputCodePageTouched)
				{
					Attempt(() => CheckWindows(
						Native.SetConsoleCP(_savedInputCodePage),
						"Restore console input code page"));

					_inputCodePageTouched = false;
				}

				if (_inputModeTouched)
				{
					Attempt(() => CheckWindows(Native.SetConsoleMode(_windowsInput, _savedInputMode),
						"Restore console input mode"));

					_inputModeTouched = false;
				}

				if (_outputModeTouched)
				{
					Attempt(() => CheckWindows(Native.SetConsoleMode(_windowsOutput, _savedOutputMode),
						"Restore console output mode"));

					_outputModeTouched = false;
				}
			}
			finally
			{
				if (_ownsSessionSlot)
				{
					_ownsSessionSlot = false;
					Interlocked.Exchange(ref s_activeSession, 0);
				}
			}
		}
	}

	private void Attempt(Action action)
	{
		try
		{
			action();
		}
		catch (Exception error)
		{
			_restorationErrors.Add(error);
		}
	}

	private void OnProcessExit(object sender, EventArgs args)
	{
		// Best effort only. Explicit disposal is the primary cleanup path.
		Dispose();
	}

	private void ThrowIfDisposed()
	{
		if (_disposed)
			throw new ObjectDisposedException(nameof(VTTerminalSession));
	}

	private static void CheckWindowsHandle(IntPtr handle, string description)
	{
		if (handle == IntPtr.Zero || handle == -1)
			throw new IOException($"No valid console handle for {description}.");
	}

	private static void CheckWindows(bool Result, string Operation)
	{
		if (!Result)
			throw new Win32Exception(Marshal.GetLastPInvokeError(), Operation + " failed.");
	}

	private static partial class Native
	{
		internal const int STD_INPUT_HANDLE = -10;
		internal const int STD_OUTPUT_HANDLE = -11;

		internal const uint ENABLE_PROCESSED_INPUT = 0x0001;
		internal const uint ENABLE_LINE_INPUT = 0x0002;
		internal const uint ENABLE_ECHO_INPUT = 0x0004;
		internal const uint ENABLE_WINDOW_INPUT = 0x0008;
		internal const uint ENABLE_MOUSE_INPUT = 0x0010;
		internal const uint ENABLE_QUICK_EDIT_MODE = 0x0040;
		internal const uint ENABLE_EXTENDED_FLAGS = 0x0080;
		internal const uint ENABLE_VIRTUAL_TERMINAL_INPUT = 0x0200;

		internal const uint ENABLE_PROCESSED_OUTPUT = 0x0001;
		internal const uint ENABLE_VIRTUAL_TERMINAL_PROCESSING = 0x0004;

		[LibraryImport("kernel32.dll", SetLastError = true)]
		internal static partial IntPtr GetStdHandle(int handle);

		[LibraryImport("kernel32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		internal static partial bool GetConsoleMode(IntPtr handle, out uint mode);

		[LibraryImport("kernel32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		internal static partial bool SetConsoleMode(IntPtr handle, uint mode);

		[LibraryImport("kernel32.dll", SetLastError = true)]
		internal static partial uint GetConsoleCP();

		[LibraryImport("kernel32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		internal static partial bool SetConsoleCP(uint codePage);

		[LibraryImport("kernel32.dll", SetLastError = true)]
		[return: MarshalAs(UnmanagedType.Bool)]
		internal static partial bool SetConsoleOutputCP(uint codePage);

		[LibraryImport("libc", SetLastError = true)]
		internal static partial int isatty(int fd);

		[LibraryImport("libc", SetLastError = true)]
		internal static partial int tcgetpgrp(int fd);

		[LibraryImport("libc")]
		internal static partial int getpgrp();
	}
}