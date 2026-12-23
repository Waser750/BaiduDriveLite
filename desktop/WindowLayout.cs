namespace Lite;

// Store the client size together with the original DPI. Window borders vary with the monitor.
internal sealed record WindowLayout(int Width,int Height,int Dpi,bool Maximized) {
    internal static readonly WindowLayout Default=new(1100,645,96,false);
    static WindowLayout Read(string path){
        try{
            var file=new FileInfo(path);
            if(!file.Exists||file.Length is <16 or >65536)return Default;
            return Vault.Read<WindowLayout>(path) is
                {Width:>0 and <=65535,Height:>0 and <=65535,Dpi:>=48 and <=960} saved ? saved : Default;
        }catch(Exception e) when(e is Problem or IOException or UnauthorizedAccessException or System.Text.Json.JsonException){
            return Default;
        }
    }
    internal (Size Minimum,Rectangle Bounds) Fit(Rectangle area,Size border,int dpi){
        int Scale(int value,int from)=>(int)Math.Round((double)value*dpi/from,MidpointRounding.AwayFromZero);
        int minW=Math.Min(area.Width,Scale(825,96)+border.Width);
        int minH=Math.Min(area.Height,Scale(510,96)+border.Height);
        int w=Math.Clamp(Scale(Width,Dpi)+border.Width,minW,area.Width);
        int h=Math.Clamp(Scale(Height,Dpi)+border.Height,minH,area.Height);
        return (new(minW,minH),new(area.X+(area.Width-w)/2,area.Y+(area.Height-h)/2,w,h));
    }
    internal static void Attach(Form form,string path){
        // Load runs after the handle has its actual monitor DPI, before the first visible frame.
        form.Load+=(_,_)=>{
            var last=Read(path);
            var layout=last.Fit(Screen.FromControl(form).WorkingArea,form.Size-form.ClientSize,form.DeviceDpi);
            form.MinimumSize=layout.Minimum;
            form.Bounds=layout.Bounds;
            if(last.Maximized)form.WindowState=FormWindowState.Maximized;
            form.Resize+=(_,_)=>{
                if(form.WindowState==FormWindowState.Maximized)last=last with{Maximized=true};
                else if(form.WindowState==FormWindowState.Normal&&form.ClientSize is {Width:>0,Height:>0} size)
                    last=new(size.Width,size.Height,form.DeviceDpi,false);
            };
            form.FormClosed+=(_,_)=>{
                try{Vault.Save(path,last);}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException){
                    System.Diagnostics.Debug.WriteLine(e.GetType().Name);
                }
            };
        };
    }
}
