using System.Reflection;

namespace Hv2;
using Input;

public abstract partial class Layer
{
	public int ZIndex { get; internal set; }

	public bool Active { get; internal set; }

	protected internal List<Widget> Widgets = [];
	
	/// <summary>
	/// A convenience dictionary provided so the client can easily store map-based state
	/// </summary>
	protected Dictionary<string, dynamic> State = [];

	public readonly Dictionary<InputEvent, Func<InputEvent, bool>> KeyActions = [];

	protected internal Hv2App Instance;

	protected Layer()
	{ }

	internal void InitializeWidgets()
	{
		InstantiateWidgets();
		AddWidgetsInternal();
	}

	protected abstract void InstantiateWidgets();

	internal void AddWidgetsInternal()
	{
		var fields = GetType().GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance).Where(p => p.IsDefined(typeof(WidgetAttribute))).ToArray();
		
		foreach (var field in fields)
		{
			var w = field.GetValue(this) as Widget;
			w.Instance = Instance;
			Widgets.Add(w);
		}
	}

	// Staticly typed bros crying rn
	public virtual void OnShow(Hv2App Instance, params dynamic[] Args)
	{ }
	
	public virtual void OnHide(Hv2App Instance)
	{ }
}