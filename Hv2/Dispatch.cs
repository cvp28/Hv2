namespace Hv2;

// Represents a closure that should be executed inline with the rest of the Hv2 Mainloop
internal class Dispatch
{
	internal Action Action;
	internal DispatchPoint When;
}
