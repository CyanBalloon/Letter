using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Letter;
internal static class Adapter {
    internal static async Task Preview(string theme, string variant, int[] picks,CancellationToken ct) {
        if(theme is not ("dark" or "light" or "compact-dark" or "compact-light")||variant is not ("raw" or "flow" or "outline" or "geometry" or "check"))throw new ArgumentException();
        int[] all=JsonDocument.Parse(File.ReadAllText(Path.Combine(Env.Out,theme+"-source.json"))).RootElement
          .GetProperty("items").EnumerateArray().Select(x=>x.GetProperty("id").GetInt32()).ToArray();
        if(picks.Length==0)picks=all;
        var rows=all.Select(id=>{
            var item=Env.Session.Load<LetterBody>("body-"+id)!.Item;
            var when=DateTimeOffset.Parse(item.Date,CultureInfo.InvariantCulture).LocalDateTime;
            var date=when.ToString("MMM d",CultureInfo.InvariantCulture);
            var group=when.Date==DateTime.Today?"Today":when.Date==DateTime.Today.AddDays(-1)?"Yesterday":date;
            var subject=Regex.Replace(item.Subject,@"(?:https?://\S+|\S+@\S+\.\S+)","[redacted]");
            foreach(var name in Env.Session.Load<string[]>("redact-"+id)??[]){
                if(name.Length>=3)subject=subject.Replace(name,"[reader]",StringComparison.OrdinalIgnoreCase);
            }
            return new { sender=item.From.Name,subject,date,group,stamp=date};
        }).ToArray();
        File.WriteAllText(Path.Combine(Env.Out,"vpn.json"),JsonSerializer.Serialize(Env.Session.Load<List<Batch>>("image-log")??[],Wire.Json));
        foreach(int id in picks) {
            int active=Array.IndexOf(all,id);if(active<0)throw new ArgumentException();
            string mode=theme+"-"+id;
            string layer=Env.Session.Load<string>("layer-"+mode)??throw new InvalidDataException();
            using var json=JsonDocument.Parse(layer,new JsonDocumentOptions{MaxDepth=192});
            var info=new ProcessStartInfo(Environment.GetEnvironmentVariable("LETTER_TEST_PYTHON")!) {
                WorkingDirectory=Path.Combine(Env.Repo,"prototypes","inbox-check"),UseShellExecute=false,
                RedirectStandardInput=true,StandardInputEncoding=new UTF8Encoding(false),CreateNoWindow=true
            };
            info.ArgumentList.Add("-I"); info.ArgumentList.Add("-B");
            info.ArgumentList.Add(Path.Combine(info.WorkingDirectory,"adapter.py"));
            info.ArgumentList.Add(variant);
            var packet=JsonSerializer.Serialize(new {mode,active,items=rows,layer=json.RootElement},new JsonSerializerOptions(Wire.Json){MaxDepth=196});
            using var proc=Process.Start(info)!;
            try {
                await proc.StandardInput.WriteAsync(packet.AsMemory(),ct);
                proc.StandardInput.Close();
                await proc.WaitForExitAsync(ct);
            } finally {
                if(!proc.HasExited)proc.Kill(true);
            }
            if(proc.ExitCode!=0)throw new InvalidDataException();
        }
    }
    internal static void Clear() {
        var folder=Path.GetFullPath(Env.Temp);
        if(!string.Equals(folder,Path.Combine(Path.GetFullPath(Env.Repo),".tools","rust-letter","inbox-check"),StringComparison.OrdinalIgnoreCase)
            ||(File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
        int count=0;
        foreach(var f in Directory.EnumerateFiles(folder,"*.bin",SearchOption.TopDirectoryOnly)){
            if(!Regex.IsMatch(Path.GetFileName(f),@"^(?:(?:redact|body|layer-(?:compact-)?(?:light|dark))-\d{1,3}|choices|image-(?:cache|log))\.bin$"))continue;
            if((File.GetAttributes(f)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException();
            File.Delete(f); count++;
        }
        Console.WriteLine("Cleared "+count+" temporary encrypted test files");
    }
}
