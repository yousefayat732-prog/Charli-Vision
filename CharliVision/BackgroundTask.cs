using System;
using System.Threading.Tasks;
namespace CharliVision;
internal static class BackgroundTask
{
    internal static async void Observe(Task task)
    {
        try { await task; }
        catch (OperationCanceledException) { }
        catch (Exception ex) { SettingsStore.Log(ex); }
    }
}