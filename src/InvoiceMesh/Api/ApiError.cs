namespace InvoiceMesh.Api;

/// <summary>The codes of the failures of the API: a program decides by them, they never change.</summary>
public static class ApiError
{
    public const string Unauthorized = "unauthorized";
    public const string Forbidden = "forbidden";
    public const string NotFound = "not_found";
    public const string BadRequest = "bad_request";
    public const string BadParameter = "bad_parameter";
    public const string NoFile = "no_file";
    public const string NoFileName = "no_file_name";
    public const string TooManyFiles = "too_many_files";
    public const string TooLarge = "too_large";

    /// <summary>None of the files could be taken; "problems" says why for each.</summary>
    public const string NothingTaken = "nothing_taken";

    /// <summary>The document is there, but what was asked for is not made yet: ask again later.</summary>
    public const string NotReady = "not_ready";

    /// <summary>It cannot be made from this document.</summary>
    public const string NotPossible = "not_possible";

    /// <summary>
    /// The place where the files are stored does not answer or is full (a NAS that is off): the request was fine and may be sent again. An import names the files to send in "notTaken".
    /// </summary>
    public const string StorageUnavailable = "storage_unavailable";

    /// <summary>The application failed: the request was fine and may be sent again.</summary>
    public const string Internal = "internal_error";
}
