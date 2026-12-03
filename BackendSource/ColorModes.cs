using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Reflection;
using System.Security.Cryptography;

internal sealed class ColorMode {
    public readonly string Id,Lut,Icc;
    public ColorMode(string id,string lut,string icc){Id=id;Lut=lut;Icc=icc;}
    public bool Native{get{return Lut=="-";}}
}

// The panel calibration travels inside HonorStandalone.exe as a zip resource.
// When no resource is compiled in, loose files next to the executable are used.
internal static class Calibration {
    const int LutSize=17*17*17*3*8;
    static string root;
    static ColorMode[] modes;
    static bool embedded;
    static readonly Dictionary<string,double[]> cache=new Dictionary<string,double[]>(StringComparer.OrdinalIgnoreCase);

    public static string Directory(){
        if(root!=null)return root;
        var assembly=Assembly.GetExecutingAssembly();
        using(var stream=assembly.GetManifestResourceStream("Calibration")){
            if(stream==null)return root=AppDomain.CurrentDomain.BaseDirectory;
            embedded=true;
            var bytes=new byte[stream.Length];
            int read=0;
            while(read<bytes.Length){int n=stream.Read(bytes,read,bytes.Length-read);if(n<=0)break;read+=n;}
            string hash;
            using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").Substring(0,16).ToLowerInvariant();
            string local=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"HonorControl","Calibration",hash);
            try{return root=Ensure(bytes,local);}
            catch(UnauthorizedAccessException){ }
            catch(IOException){ }
            return root=Ensure(bytes,Path.Combine(Path.GetTempPath(),"HonorControl","Calibration",hash));
        }
    }

    static string Ensure(byte[] zipBytes,string target){
        if(!File.Exists(Path.Combine(target,"modes.tsv")))Extract(zipBytes,target);
        return target;
    }

    static void Extract(byte[] zipBytes,string target){
        System.IO.Directory.CreateDirectory(target);
        using(var archive=new ZipArchive(new MemoryStream(zipBytes),ZipArchiveMode.Read))
            foreach(var entry in archive.Entries){
                if(String.IsNullOrEmpty(entry.FullName)||entry.FullName.EndsWith("/",StringComparison.Ordinal))continue;
                string path=Path.Combine(target,entry.Name);
                using(var input=entry.Open())using(var output=File.Create(path))input.CopyTo(output);
            }
    }

    public static ColorMode[] Modes(){
        if(modes!=null)return modes;
        string directory=Directory();
        var list=new List<ColorMode>();
        string table=Path.Combine(directory,"modes.tsv");
        if(File.Exists(table)){
            foreach(string raw in File.ReadAllLines(table)){
                string line=raw.Trim();
                if(line.Length==0||line.StartsWith("#",StringComparison.Ordinal))continue;
                string[] parts=line.Split('\t');
                if(parts.Length<3)throw new InvalidDataException("Invalid color mode table.");
                string lut=parts[1].Trim();
                if(lut!="-"&&!File.Exists(Path.Combine(directory,lut)))continue;
                list.Add(new ColorMode(parts[0].Trim(),lut,parts[2].Trim()));
            }
        }else{
            // Loose legacy files: native plus the sRGB/P3 pair imported for one panel.
            string baseDirectory=AppDomain.CurrentDomain.BaseDirectory;
            list.Add(new ColorMode("native","-","HonorNative.icc"));
            if(File.Exists(Path.Combine(baseDirectory,"sRGB.lut")))
                list.Add(new ColorMode("srgb","sRGB.lut",File.Exists(Path.Combine(baseDirectory,"HonorsRGB.icc"))?"HonorsRGB.icc":"MagicP3.icc"));
            if(File.Exists(Path.Combine(baseDirectory,"P3.lut")))
                list.Add(new ColorMode("p3","P3.lut",File.Exists(Path.Combine(baseDirectory,"HonorP3.icc"))?"HonorP3.icc":"MagicP3.icc"));
        }
        if(list.Count==0)throw new InvalidDataException("No color mode is available.");
        return modes=list.ToArray();
    }

    public static ColorMode Find(string id){
        if(String.IsNullOrEmpty(id))return null;
        id=id.Trim();
        foreach(var mode in Modes())if(mode.Id.Equals(id,StringComparison.OrdinalIgnoreCase))return mode;
        string alias=id.Equals("srgb",StringComparison.OrdinalIgnoreCase)?"web":id.Equals("p3",StringComparison.OrdinalIgnoreCase)?"photo":null;
        if(alias!=null)foreach(var mode in Modes())if(mode.Id.Equals(alias,StringComparison.OrdinalIgnoreCase))return mode;
        return null;
    }

    public static string LutPath(ColorMode mode){return mode.Native?null:Path.Combine(Directory(),mode.Lut);}

    public static double[] LoadLut(string path){
        double[] hit;
        if(cache.TryGetValue(path,out hit))return hit;
        byte[] bytes=File.ReadAllBytes(path);
        if(bytes.Length!=LutSize)throw new InvalidDataException("Unexpected calibration size.");
        var data=new double[bytes.Length/8];Buffer.BlockCopy(bytes,0,data,0,bytes.Length);
        foreach(double value in data)if(Double.IsNaN(value)||Double.IsInfinity(value)||value<0||value>1)throw new InvalidDataException("Invalid LUT value.");
        cache[path]=data;
        return data;
    }

    public static double[] ReadLut(ColorMode mode){return mode.Native?null:LoadLut(LutPath(mode));}

    static double Rmse(double[] left,double[] right){
        double sum=0;
        for(int i=0;i<left.Length;i++){double d=left[i]-right[i];sum+=d*d;}
        return Math.Sqrt(sum/left.Length);
    }

    // Matches the hardware LUT against the known calibration blocks. When display
    // effects are active the base block is found through the expected effect output.
    public static ColorMode Detect(double[] current,int samples,DisplayEffects effects,out double error,out bool effectsVerified){
        var all=Modes();error=Double.MaxValue;effectsVerified=false;
        if(current==null)return Find("native");
        if(effects!=null&&effects.Active){
            foreach(var mode in all){
                if(!mode.Native&&!File.Exists(LutPath(mode)))continue;
                double[] calibration=mode.Native?null:LoadLut(LutPath(mode));
                for(int hour=0;hour<(effects.Style=="reading"?24:6);hour+=6){
                    double[] expected=effects.Apply(calibration,samples,hour);
                    double max=0;
                    for(int i=0;i<current.Length;i++)max=Math.Max(max,Math.Abs(current[i]-expected[i]));
                    if(max<=.002){error=0;effectsVerified=true;return mode;}
                }
            }
        }
        ColorMode best=null;
        foreach(var mode in all){
            if(mode.Native||!File.Exists(LutPath(mode)))continue;
            double rmse=Rmse(current,LoadLut(LutPath(mode)));
            if(rmse<error){error=rmse;best=mode;}
        }
        if(best!=null&&error<=.002)return best;
        return null;
    }

    public static object Describe(){
        var list=new List<object>();
        foreach(var mode in Modes())
            list.Add(new{Id=mode.Id,Lut=mode.Lut,Icc=mode.Icc,Native=mode.Native,Available=File.Exists(Path.Combine(Directory(),mode.Icc))});
        return new{Modes=list.ToArray(),Directory=Directory(),Embedded=embedded};
    }
}