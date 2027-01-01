using System;
using System.Threading.Tasks;
using XIVCinema.Core;

namespace XIVCinema.Player;

// Lazy worker for the three immutable stand-in textures. No WinForms windows or GPU API calls here.
// Avoid doing GDI+ initialization and procedural art generation on the game's first draw.
internal sealed class Artwork : IDisposable
{
    private readonly Task<VideoFrame>?[] images = new Task<VideoFrame>?[6];
    private bool disposed;
    public VideoFrame? TryGet(long token, DisplayFormat format)
    {
        ObjectDisposedException.ThrowIf(disposed,this);
        int kind=token<0?2:token>0?1:0;
        int slot=kind+(format.FullHD?3:0);
        var task=images[slot]??=Task.Run(()=>
        {
            VideoFrame Create()=>kind==2?LightCard.Create():Splash.Create(kind==1);
            if (!format.FullHD)return Create();
            using var hd=Create();
            return hd.Resize(format);
        });
        return task.IsCompleted?task.GetAwaiter().GetResult():null;
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        foreach(var task in images)
        {
            if(task==null)continue;
            _=task.ContinueWith(done=>
            {
                if(done.IsCompletedSuccessfully)done.Result.Dispose();
                else _=done.Exception;
            },TaskScheduler.Default);
        }
    }
}