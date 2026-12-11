// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

// Home's visualizer: a cloud of round dots, drawn by the graphics card (see HalftoneWave.cs).
//
// The app works out how big each dot is (one texel per dot, a few thousand of them) and hands that over as a
// tiny picture each frame; this only paints the dots.
//
//   fxc /T ps_2_0 /E Dots /O3 /Fo HalftoneWave.ps HalftoneWave.fx

sampler2D input : register(s0);  // the element itself (transparent, unused)
sampler2D dots : register(s1);   // one texel per dot: red = size, green = opacity, blue = how far toward white

float4 grid : register(c0);    // columns, rows, dot radius of a full cell (px)
float4 accent : register(c1);  // color

float4 Dots(float2 uv : TEXCOORD) : COLOR
{
    float2 at = uv * grid.xy;
    float2 cell = floor(at) + 0.5;
    float4 spot = tex2D(dots, cell / grid.xy);
    float d = length(at - cell) * 2 * grid.z;  // px from the dot's middle
    float radius = spot.r * grid.z * 1.12;
    float a = saturate(radius - d + 0.6) * saturate(spot.r * 8) * spot.g;
    return float4(lerp(accent.rgb, 1, spot.b) * a, a);  // premultiplied
}
