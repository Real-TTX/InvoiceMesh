using InvoiceMesh.Configuration;
using MatPlatform;

namespace InvoiceMesh.Services;

/// <summary>
/// The public address of this installation: <c>MAT_PUBLIC_URL</c> or <c>INVOICEMESH__Server__PublicUrl</c> (then it is fixed), else what the administrator entered
/// (<c>Einstellungen → Sicherheit</c>, or a shell through the platform API).
/// </summary>
public sealed class InstanceSettings(ConfigStore config, MatPlatformSettings platform)
{
    /// <summary>The address without a slash at the end; null when none is set (then the address of the request counts).</summary>
    public string? PublicUrl => platform.AppPublicUrl ?? (config.Current.Server.PublicUrl is { Length: > 0 } url ? url : null);

    /// <summary>The environment variable that sets the address; null when it can be changed on the page.</summary>
    public string? PublicUrlVariable => platform.AppPublicUrl is not null ? MatPlatformSettings.PublicUrlVariable
        : ConfigStore.FromEnvironment(nameof(ServerConfig.PublicUrl)) ? "INVOICEMESH__Server__PublicUrl" : null;

    public bool PublicUrlFixed => PublicUrlVariable is not null;

    /// <summary>Null when the text is an address (or empty), otherwise false.</summary>
    public static bool IsAddress(string? url)
        => string.IsNullOrWhiteSpace(url) || (Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0);

    /// <summary>Saves the address; false when it is none or when it is fixed.</summary>
    public bool SetPublicUrl(string? url)
    {
        if (PublicUrlFixed || !IsAddress(url))
        {
            return false;
        }

        config.Update(c => c.Server.PublicUrl = (url ?? "").Trim().TrimEnd('/'));
        return true;
    }
}

/// <summary>Absolute addresses for links that are handed on: the public address of the installation, else the address of the request.</summary>
public sealed class PublicUrl(InstanceSettings instance, IHttpContextAccessor accessor)
{
    public string Absolute(string path)
    {
        var baseUrl = instance.PublicUrl
            ?? (accessor.HttpContext is { } http ? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}" : "http://localhost:2308");
        return baseUrl + (path.StartsWith('/') ? path : "/" + path);
    }
}
