using Cosmo;

namespace Hv2.Widgets;

// Literally just a passthrough for direct access to the underlying renderer
public class DrawTool : Widget
{
    public Action<RendererBase> DrawAction { get; set; }

    public DrawTool(Action<RendererBase> DrawAction)
    {
        this.DrawAction = DrawAction;
    }

    public override void Draw(RendererBase r) => DrawAction(r);
}
