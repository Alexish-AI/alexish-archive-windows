using System.Threading.Channels;

namespace Alexish.Archive;

// Tiny wakeable schedule for voluntary local update checks. It owns no timer
// thread pool or persistence of its own: the settings object is authoritative
// and the loop waits one interval between checks. A settings change wakes it
// to recompute the wait; disabling consent leaves it blocked on the signal.
internal sealed class UpdateMonitor
{
    private readonly UpdateService updates;
    private readonly Func<TimeSpan,CancellationToken,Task> delay;
    private readonly Channel<bool> wake=Channel.CreateUnbounded<bool>(new(){SingleReader=true,AllowSynchronousContinuations=false});

    internal UpdateMonitor(UpdateService updates,Func<TimeSpan,CancellationToken,Task>? delay=null)
    {
        this.updates=updates;this.delay=delay??Task.Delay;
    }

    internal void Signal()=>wake.Writer.TryWrite(true);

    internal async Task Run(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            var state=updates.ScheduleState();
            if(!state.Enabled||string.IsNullOrWhiteSpace(state.Directory)||state.IntervalHours<=0)
            {
                try{await wake.Reader.ReadAsync(stop);}catch(OperationCanceledException){break;}
                continue;
            }
            var interval=TimeSpan.FromHours(state.IntervalHours);
            using var linked=CancellationTokenSource.CreateLinkedTokenSource(stop);
            var waiting=delay(interval,linked.Token);
            var wakeWait=wake.Reader.ReadAsync(linked.Token).AsTask();
            var first=await Task.WhenAny(waiting,wakeWait);
            if(first==waiting&&waiting.IsCompletedSuccessfully)
            {
                linked.Cancel();
                try{await wakeWait;}catch(OperationCanceledException){}catch(ChannelClosedException){}
                var current=updates.ScheduleState();
                if(!current.Enabled||string.IsNullOrWhiteSpace(current.Directory)||current.IntervalHours<=0)continue;
                updates.CheckScheduled(stop);
                continue;
            }
            // A settings change or shutdown interrupted the wait: re-evaluate
            // consent and interval in the next iteration.
            linked.Cancel();
            try{await Task.WhenAll(waiting,wakeWait);}
            catch(OperationCanceledException){}catch(ChannelClosedException){}
        }
    }
}
