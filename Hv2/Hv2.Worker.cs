using System.Threading.Channels;
using System.Diagnostics;
using System.Collections.Concurrent;

using Cosmo;

namespace Hv2;
using Input;

public partial class Hv2App
{
	private readonly Thread Hv2Worker;

    // If we're running directly in an interactive terminal, this terminal session should be used
    // Else, if we're running in "headless" mode (input/output redirected), use streams below
    private readonly VTTerminalSession TerminalSession;

    private readonly VTInputParser InputParser;

    /// <summary>
    /// Denotes if the current app is running directly in an interactive terminal (not headless)
    /// </summary>
    public readonly bool IsInteractive;

	internal readonly ConcurrentQueue<InputEvent> InputBuffer = [];

	private void Hv2WorkerProc()
	{
        // In case there are multiple Hv2 instances in a process
        Thread.CurrentThread.Name = "Hv2 Worker " + Environment.CurrentManagedThreadId;

		while (Running)
		{
            if (!TryGetInput(out var Buffer))
            {
				Thread.Yield();
				continue;
            }

            foreach (var b in Buffer)
                InputParser.Feed(b);

            // If we made it out of the previous loop with a pending escape, we'll assume the user pressed the Escape key
            // I believe this is a safe assumption because other input types should come in as whole sequences that will be read continuously to their end
            // If a single 0x1B sequence makes it to this point, it should be an authentic Escape keypress and not just a sequence being cutoff
            if (InputParser.HasPendingEscape)
                InputParser.FlushEscape();

            while (InputParser.TryReadEvent(out var evt))
                InputBuffer.Enqueue(evt);

            Thread.Yield();
		}
	}
}
