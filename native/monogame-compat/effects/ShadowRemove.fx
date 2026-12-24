// ShadowRemove.fx — reconstruction of Stardew Valley's Content/Effects/ShadowRemoveMG3.8.0.xnb
// (no HLSL source ships with the game; semantics recovered from the MGFX v9/OpenGL payload:
// pixels with alpha < 0.8 are discarded, otherwise texture * color is returned).
//
// Compiled for MonoGame 3.8.6.1 DesktopVK with:
//   dotnet mgfxc.dll ShadowRemove.fx ShadowRemove.vk.mgfxo /Profile:Vulkan
// Pixel-shader only: Stardew passes this Effect to SpriteBatch.Begin, which keeps its own
// SpriteEffect vertex shader and only applies pass pixel shaders (MonoGame 3.8.0.1641 behaviour).
// Self-contained: the macros below are the SM6/Vulkan subset of MonoGame's Macros.fxh.

Texture2D<float4> Texture : register(t0);
sampler TextureSampler : register(s0);

struct VSOutput
{
    float4 position : SV_Position;
    float4 color    : COLOR0;
    float2 texCoord : TEXCOORD0;
};

float4 ShadowRemovePixelShader(VSOutput input) : SV_Target0
{
    float4 texColor = Texture.Sample(TextureSampler, input.texCoord);
    texColor.a = (texColor.a >= 0.8) ? texColor.a : 0.0;
    return texColor * input.color;
}

technique Technique1
{
    pass Pass1
    {
        PixelShader = compile ps_6_0 ShadowRemovePixelShader();
    }
}
