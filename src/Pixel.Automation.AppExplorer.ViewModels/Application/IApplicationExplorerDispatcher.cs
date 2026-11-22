using System.Windows;
using System.Windows.Threading;

namespace Pixel.Automation.AppExplorer.ViewModels.Application;

/// <summary>Runs explorer updates on the Designer UI dispatcher.</summary>
public interface IApplicationExplorerDispatcher
{
    Task InvokeAsync(Func<Task> operation);
}

/// <summary>Dispatches asynchronous explorer work through the current WPF application.</summary>
public sealed class ApplicationExplorerDispatcher : IApplicationExplorerDispatcher
{
    public Task InvokeAsync(Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.CheckAccess())
            return operation();

        return dispatcher.InvokeAsync(operation).Task.Unwrap();
    }
}
