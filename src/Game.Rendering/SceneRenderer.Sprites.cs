namespace Game.Rendering;

public sealed partial class SceneRenderer
{
    // Placeholder: one draw per sprite, no additive blending or shapes yet.
    private void RenderSprites()
    {
        foreach (var (sprite, _) in _sprites) Point(sprite.Position, sprite.Radius, sprite.Color, sprite.MinPixels);
    }
}
