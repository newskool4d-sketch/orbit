using System;
using System.Threading.Tasks;

namespace Orbit;

// Called on the window dispatcher. Multiple folder changes during a scan need one new pass.
internal sealed class RefreshQueue
{
    Task? active;
    bool forcePending;

    public Task Run(bool force,Func<bool,Task> scan)
    {
        if(active!=null) {
            forcePending|=force;
            return active;
        }
        var completion=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        active=completion.Task;
        _=Drain(force,scan,completion);
        return completion.Task;
    }

    async Task Drain(bool force,Func<bool,Task> scan,TaskCompletionSource completion)
    {
        Exception? failure;
        do {
            forcePending=false;
            try {await scan(force);failure=null;}
            catch(Exception error){failure=error;}
            force=forcePending;
        } while(force);
        active=null;
        if(failure==null)completion.SetResult();else completion.SetException(failure);
    }
}
