// fxc /T ps_2_0 /E main /O3 /Fo InkEdge.ps InkEdge.hlsl
// Input is the premultiplied glyph layer only. No desktop or wallpaper sampling.
sampler2D ink : register(s0);
float4 stepUV : register(c0);
float4 rim : register(c1);

float4 main(float2 uv : TEXCOORD) : COLOR {
    float4 c = tex2D(ink, uv);
    float2 x = stepUV.xy, y = stepUV.zw;
    float a = max(tex2D(ink, uv+x).a, tex2D(ink, uv-x).a);
    float b = max(tex2D(ink, uv+y).a, tex2D(ink, uv-y).a);
    float d = max(tex2D(ink, uv+x+y).a, tex2D(ink, uv-x-y).a);
    float e = max(tex2D(ink, uv+x-y).a, tex2D(ink, uv-x+y).a);
    float edge = saturate(max(max(a,b), max(d,e)*0.56)*1.22);
    float cover = (1-c.a)*edge*rim.a;
    return c + float4(rim.rgb*cover,cover);
}
