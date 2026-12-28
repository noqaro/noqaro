namespace Noqaro.Extensibility;

public interface IUriHandler
{
    Task HandleUriAsync(UriCallbackContext context, CancellationToken cancellationToken = default);
}

public interface IUriCallbacks
{
    UriCallbackRegistration Create(UriCallbackOptions? options = null);

    bool Revoke(UriRouteToken token);
}
