using System.Windows.Media.Effects;

namespace TideDock.Panels;

// Frozen shared instances. One pixel of contrast at the glyph boundary,
// not a rectangle behind each label. WPF supplies derivatives at display DPI.
public sealed class InkEdge : ShaderEffect {
    static readonly DependencyProperty InputProperty=RegisterPixelShaderSamplerProperty(
        "Input",typeof(InkEdge),0,SamplingMode.NearestNeighbor);
    static readonly DependencyProperty RimProperty=DependencyProperty.Register(
        "Rim",typeof(Color),typeof(InkEdge),new UIPropertyMetadata(Colors.Black,PixelShaderConstantCallback(1)));
    public Brush Input {get=>(Brush)GetValue(InputProperty);set=>SetValue(InputProperty,value);}
    public Color Rim {get=>(Color)GetValue(RimProperty);set=>SetValue(RimProperty,value);}
    public InkEdge(){
        PixelShader=new PixelShader{UriSource=new Uri("pack://application:,,,/TideDock.Panels;component/InkEdge.ps")};
        DdxUvDdyUvRegisterIndex=0;
        PaddingLeft=PaddingTop=PaddingRight=PaddingBottom=2;
        UpdateShaderValue(InputProperty);UpdateShaderValue(RimProperty);
    }
    static Effect Create(Color color){
        try{
            if(RenderCapability.IsPixelShaderVersionSupported(2,0)){
                var edge=new InkEdge{Rim=color};edge.Freeze();return edge;
            }
        }catch(Exception e){Trace.TraceWarning("InkEdge: "+e.GetType().Name);}
        var shadow=new DropShadowEffect{Color=color,Opacity=1,BlurRadius=2,ShadowDepth=0};
        shadow.Freeze();return shadow;
    }
    static readonly Lazy<Effect> black=new(()=>Create(Color.FromArgb(198,0,0,0)));
    static readonly Lazy<Effect> white=new(()=>Create(Color.FromArgb(212,255,255,255)));
    internal static Effect For(bool dark)=>dark?black.Value:white.Value;
}
