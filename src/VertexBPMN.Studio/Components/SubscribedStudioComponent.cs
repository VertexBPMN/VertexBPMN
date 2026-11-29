using Microsoft.AspNetCore.Components;

namespace VertexBPMN.Studio.Components;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public Razor components derive from this base.")]
public abstract class SubscribedStudioComponent : ComponentBase, IDisposable
{
    private bool _disposed;

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            ReleaseSubscriptions();
        }
    }

    protected abstract void ReleaseSubscriptions();
}
