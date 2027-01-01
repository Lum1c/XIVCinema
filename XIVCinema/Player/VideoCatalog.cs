using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using XIVCinema.Core;

namespace XIVCinema.Player;

internal readonly record struct Listing(string Title,string Part,int Seconds,int PartCount)
{
    public bool Known => !string.IsNullOrEmpty(Title);
    public string Short(int max)
    {
        if (!Known) return "";
        var s=Part.Length>0 ? Title+" · "+Part : Title;
        var b=new StringBuilder(64);
        int width=0;
        foreach (var c in s.EnumerateRunes())
        {
            width += c.IsAscii ? 1 : 2;
            if (width>max) { b.Append('…'); break; }
            b.Append(c);
        }
        return b.ToString();
    }
}

/// <summary>
/// Optional, in-memory Bilibili display labels. No playback links or credentials are fetched.
/// The browser's actual timeupdate/ended state is authoritative; metadata is never used as a clock.
/// </summary>
internal sealed class VideoCatalog : IDisposable
{
    private readonly Dictionary<string,Info?> cache=[];
    private readonly HttpClient client;
    private Task<Info?>? pending;
    private string? fetching;
    private long next;
    private bool disposed;

    public VideoCatalog() : this(new HttpClientHandler
    {
        AllowAutoRedirect=false, UseCookies=false,
        AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate|DecompressionMethods.Brotli
    }) {}
    internal VideoCatalog(HttpMessageHandler handler)
    {
        client=new HttpClient(handler,true){Timeout=TimeSpan.FromSeconds(8),MaxResponseContentBufferSize=512*1024};
        client.DefaultRequestHeaders.UserAgent.ParseAdd("XIVCinema/0.6.0");
    }
    internal sealed record Info(string Id,string Title,int DefaultDuration,int Count,Dictionary<int,(string Label,int Duration)> Parts)
    {
        public Listing Describe(Video v)
        {
            if(v.Id!=Id || !v.Valid)return default;
            if(!Parts.TryGetValue(v.Part,out var page))return new(Title,"",v.Part==1?DefaultDuration:0,Count);
            return new(Title,Count>1 && page.Label!=Title?page.Label:"",page.Duration,Count);
        }
    }
    public Listing Find(Video video) => cache.TryGetValue(video.Id,out var data) && data!=null ? data.Describe(video):default;

    private static string Sanitize(string? s)
    {
        if(string.IsNullOrWhiteSpace(s))return "";
        var result=new StringBuilder(128);
        foreach(var c in s.EnumerateRunes())
        {
            if(result.Length>=200)break;
            if(Rune.IsControl(c) || c.Value is >=0x202A and <=0x202E or >=0x2066 and <=0x2069 or >=0xE000 and <=0xF8FF)continue;
            result.Append(c);
        }
        return result.ToString().Trim();
    }
    internal static Info? Parse(string id,ReadOnlyMemory<byte> data)
    {
        if(data.Length is 0 or >512*1024)return null;
        static int Number(JsonElement item,string name) =>
            item.TryGetProperty(name,out var e)&&e.ValueKind==JsonValueKind.Number&&e.TryGetInt32(out var n)&&n is >0 and <=Timeline.MaxSeconds?n:0;
        static string Label(JsonElement item,string name)=>
            item.TryGetProperty(name,out var e)&&e.ValueKind==JsonValueKind.String?Sanitize(e.GetString()):"";
        try
        {
            using var doc=JsonDocument.Parse(data,new(){MaxDepth=32});
            var root=doc.RootElement;
            if(!root.TryGetProperty("code",out var code)||!code.TryGetInt32(out var ok)||ok!=0||
                !root.TryGetProperty("data",out var json)||json.ValueKind!=JsonValueKind.Object||Label(json,"bvid")!=id)return null;
            var title=Label(json,"title");
            if(title.Length==0)return null;
            var result=new Dictionary<int,(string,int)>();
            if(json.TryGetProperty("pages",out var pages)&&pages.ValueKind==JsonValueKind.Array)
            {
                foreach(var entry in pages.EnumerateArray())
                {
                    if(entry.ValueKind!=JsonValueKind.Object) continue;
                    var part=Number(entry,"page");
                    if(part is <1 or >Video.MaxPart)continue;
                    result[part]=(Label(entry,"part"),Number(entry,"duration"));
                }
            }
            return new(id,title,Number(json,"duration"),Math.Max(Number(json,"videos"),result.Count),result);
        }
        catch(JsonException){return null;}
        catch(InvalidOperationException){return null;}
    }

    private async Task<Info?> Fetch(string id)
    {
        try
        {
            var bytes=await client.GetByteArrayAsync("https://api.bilibili.com/x/web-interface/view?bvid="+id).ConfigureAwait(false);
            return Parse(id,bytes);
        }
        catch(Exception) { return null; } // fail to BV labels only; don't stop or retry the video
    }

    // All mutations are on the framework thread. One bounded public request at a time.
    public void Pump(IReadOnlyList<PlayItem> list,long now)
    {
        if(disposed)return;
        if(pending!=null)
        {
            if(!pending.IsCompleted)return;
            if(cache.Count>=32)cache.Remove(cache.Keys.First());
            cache[fetching!]=pending.Status==TaskStatus.RanToCompletion?pending.Result:null;
            fetching=null; pending=null;
        }
        if(now<next || list.Count==0)return;
        next=now+1000;
        foreach(var item in list)
        {
            if(!item.Video.Valid || cache.ContainsKey(item.Video.Id))continue;
            fetching=item.Video.Id;
            pending=Fetch(fetching);
            next=now+2500;
            return;
        }
    }

    public void Dispose()
    {
        disposed=true;
        client.Dispose();
        cache.Clear();
        pending=null; fetching=null;
    }
}