namespace Ungenuity.Presentation.Services;

public interface IUiDispatcher
{
    void Invoke(Action action);

    Task InvokeAsync(Action action);
}
