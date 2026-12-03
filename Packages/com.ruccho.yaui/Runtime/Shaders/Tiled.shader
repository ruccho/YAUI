Shader "Yaui/Tiled Image"
{
    // A material for YauiElement.Material that repeats the texture of a YauiRawImage over its content box instead of
    // stretching it. A tile is the size of the texture in texels times _YauiTileScale (canvas units), and the tiles
    // start at the top-left of the content box, moved by _YauiTileOffset. The repetition is the texture's own: set its
    // Wrap Mode to Repeat. Raw images are never atlased, so the tiles sample the whole texture without seams; the UV
    // rect of the raw image is ignored. The box of the element and other primitives without a texture are drawn as by
    // the uber shader.
    Properties
    {
        // Canvas units per texel of the texture.
        _YauiTileScale ("Tile Scale", Float) = 1
        // Moves the tiles right and down, in canvas units (scroll it to animate the tiles).
        _YauiTileOffset ("Tile Offset", Vector) = (0, 0, 0, 0)

        [HideInInspector] _YauiStencilRef ("Stencil Ref", Float) = 0
        [HideInInspector] _YauiStencilComp ("Stencil Comparison", Float) = 8
        [HideInInspector] _YauiStencilPass ("Stencil Pass", Float) = 0
    }

    HLSLINCLUDE
    #pragma target 4.5
    #define YAUI_PIXEL_CLIP
    #include "Packages/com.ruccho.yaui/Runtime/Shaders/Yaui.hlsl"

    float _YauiTileScale;
    float4 _YauiTileOffset;

    // Replaces the UV of an image primitive by the position of the pixel in the tiles of its texture.
    Varyings Tile(Varyings i)
    {
        uint flags = (uint)i.params.y;
        if (flags & YAUI_FLAG_IMAGE)
        {
            float4 size = _YauiAtlasParams[TextureSlot(flags)];
            float2 tile = max(float2(size.x, size.z) * _YauiTileScale, 1e-4);
            // From the top-left of the shape, Y down; the top of the texture (V = 1) is at the top of a tile.
            float2 position = (i.local.xy + i.local.zw - _YauiTileOffset.xy) / tile;
            i.uv = float2(position.x, 1.0 - position.y);
        }

        return i;
    }

    half4 FragTiledOverlay(Varyings i) : SV_Target { return FragImpl(Tile(i), false); }
    half4 FragTiledWorld(Varyings i) : SV_Target { return FragImpl(Tile(i), true); }
    half4 FragTiledMask(Varyings i) : SV_Target { return FragMaskImpl(Tile(i), false); }
    ENDHLSL

    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" }
        Blend One OneMinusSrcAlpha
        ZWrite Off
        Cull Off
        Stencil
        {
            Ref [_YauiStencilRef]
            Comp [_YauiStencilComp]
            Pass [_YauiStencilPass]
        }

        Pass
        {
            Name "Overlay"
            Tags { "LightMode" = "YauiOverlay" }
            ZTest Always

            HLSLPROGRAM
            #pragma vertex VertOverlay
            #pragma fragment FragTiledOverlay
            ENDHLSL
        }

        Pass
        {
            Name "World"
            ZTest LEqual

            HLSLPROGRAM
            #pragma vertex VertWorld
            #pragma fragment FragTiledWorld
            ENDHLSL
        }

        // The shape of a YauiMask on the element: the alpha of the tiles.
        Pass
        {
            Name "MaskOverlay"
            ZTest Always
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex VertMaskOverlay
            #pragma fragment FragTiledMask
            ENDHLSL
        }
    }
}
