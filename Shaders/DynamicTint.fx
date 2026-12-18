// SPDX-FileCopyrightText: 2026 YesD3v
// SPDX-License-Identifier: GPL-3.0-only

// Covers in the background's color (Settings, Covers, Dynamic Color; see DynamicTint.cs). The picture itself is
// grey: its shadows turn into a deep shade of the color, its middle into the color, and white stays white.
//
//   fxc /T ps_2_0 /E Tint /O3 /Fo DynamicTint.ps DynamicTint.fx

sampler2D input : register(s0);
float4 color : register(c0);

float4 Tint(float2 uv : TEXCOORD) : COLOR
{
    float4 c = tex2D(input, uv);
    float light = dot(c.rgb, float3(0.299, 0.587, 0.114)) / max(c.a, 0.001);
    light = 0.04 + 0.96 * light;
    float3 tinted = light < 0.5 ? color.rgb * light * 2 : lerp(color.rgb, 1, light * 2 - 1);
    return float4(tinted * c.a, c.a);  // premultiplied
}
