using Microsoft.JSInterop;

namespace VertexBPMN.Studio.Services;

internal static class StudioBrowserInterop
{
    // A closed circuit cannot complete an editor operation. Preserve other JS errors for
    // the caller and never substitute a document, successful write, or positive confirmation.
    public static async ValueTask<IJSObjectReference> ImportModuleAsync(this IJSRuntime browser, string path)
    {
        try
        {
            return await browser.InvokeAsync<IJSObjectReference>("import", path);
        }
        catch (JSDisconnectedException exception)
        {
            throw CircuitClosed(exception);
        }
    }

    public static async ValueTask<T> InvokeEditorAsync<T>(this IJSObjectReference module, string identifier, params object?[] args)
    {
        try
        {
            return await module.InvokeAsync<T>(identifier, args);
        }
        catch (JSDisconnectedException exception)
        {
            throw CircuitClosed(exception);
        }
    }

    public static async ValueTask InvokeEditorAsync(this IJSObjectReference module, string identifier, params object?[] args)
    {
        try
        {
            await module.InvokeVoidAsync(identifier, args);
        }
        catch (JSDisconnectedException exception)
        {
            throw CircuitClosed(exception);
        }
    }

    public static async ValueTask<bool> ConfirmBrowserActionAsync(this IJSRuntime browser, string message, CancellationToken? cancellationToken = null)
    {
        try
        {
            return cancellationToken.HasValue
                ? await browser.InvokeAsync<bool>("confirm", cancellationToken.Value, message)
                : await browser.InvokeAsync<bool>("confirm", message);
        }
        catch (JSDisconnectedException)
        {
            return false;
        }
    }

    public static async ValueTask DownloadFileAsync(this IJSRuntime browser, string fileName, string dataUri, CancellationToken? cancellationToken = null)
    {
        try
        {
            if (cancellationToken.HasValue)
            {
                await browser.InvokeVoidAsync("downloadFile", cancellationToken.Value, fileName, dataUri);
            }
            else
            {
                await browser.InvokeVoidAsync("downloadFile", fileName, dataUri);
            }
        }
        catch (JSDisconnectedException exception)
        {
            throw CircuitClosed(exception);
        }
    }

    private static OperationCanceledException CircuitClosed(JSDisconnectedException cause) =>
        new("The browser disconnected before the Studio operation completed.", cause);
}
