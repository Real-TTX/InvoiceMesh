namespace InvoiceMesh.Services.Automation;

/// <summary>
/// How large a request may be. A form needs little; without a limit of its own everybody, signed in or not, could make the server swallow hundreds of megabytes on any address. The places
/// that take files in ask for more.
/// </summary>
public static class UploadLimits
{
    /// <summary>Any form, and the import of a schema or a mapping.</summary>
    public const long Form = 8L * 1024 * 1024;

    /// <summary>The upload page and the API: several documents or a ZIP in one request. How large a single document may be is a setting.</summary>
    public const long Upload = 210L * 1024 * 1024;

    /// <summary>What a ZIP may hold when it is unpacked, all files together.</summary>
    public const long Unpacked = 500L * 1024 * 1024;
}
