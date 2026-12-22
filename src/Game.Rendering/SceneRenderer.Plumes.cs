using System.Numerics;

namespace Game.Rendering;

public sealed partial class SceneRenderer
{
    // Placeholder: a string of soft points. Replaced by a real exhaust shader.
    private void RenderPlumes()
    {
        foreach (var plume in _plumes)
            for (int i = 0; i < 14; i++)
            {
                float s = i / 13f;
                Point(plume.Position + plume.Direction * (plume.NozzleRadius * (1 + s * 14 * plume.Throttle)),
                    plume.NozzleRadius * (1 + s * (.6f + 2 * plume.Expansion)), new Vector4(plume.Color, (1 - s) * .55f * plume.Throttle), 0);
            }
    }
}
