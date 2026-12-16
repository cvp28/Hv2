namespace Hv2;

// Decides when a closure should be executed for those that are dispatched to run inline with the rest of the Hv2 Mainloop
public enum DispatchPoint
{
	BeforeSizing,
	AfterSizing,
	
	BeforeInput,
	AfterInput,

	BeforeRendering,
	AfterRendering,

	BeforeStatusMessages,
	AfterStatusMessages
}
