using Cosmo;
using Hv2.Input;

namespace Hv2;

public abstract partial class Widget
{
    public bool Visible = true;

	/// <summary>
	/// Toggles whether OnFocused or OnDefocused will be called when the widget gains or looses focus, respectively. (default true)
	/// </summary>
	public bool EnableFocusChangeEvents = true;

	protected internal Hv2App Instance;

	public Dictionary<InputEvent, Action<InputEvent>> KeyActions = [];

	public virtual partial void OnFocused();
	public virtual partial void OnDefocused();

	public virtual partial void OnFocused()
	{
		if (!EnableFocusChangeEvents) return;
	}

	public virtual partial void OnDefocused()
	{
        if (!EnableFocusChangeEvents) return;
    }

	public virtual void Draw(RendererBase r) { }

	public virtual partial void OnInput(InputEvent evt);

	public virtual partial void OnInput(InputEvent evt)
	{
		if (KeyActions.TryGetValue(evt, out var action)) 
			action(evt);
	}

	/// <summary>
	/// Receives input events from Hv2 regardless of focus state
	/// </summary>
	/// <param name="evt"></param>
	public virtual void OnAllInput(InputEvent evt) { }
}