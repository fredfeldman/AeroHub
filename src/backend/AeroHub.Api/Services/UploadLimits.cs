using AeroHub.Infrastructure.Imports;

namespace AeroHub.Api.Services;

/// <summary>Checks an import upload's declared size before any of it is read.</summary>
public static class UploadLimits
{
    /// <summary>
    /// A problem response when the upload can't be accepted, or null when it can. The length
    /// is required: without it the 64 MB limit could only stop the upload partway through,
    /// after records from the first part of the file were already imported.
    /// </summary>
    public static IResult? Check(long? contentLength)
    {
        if (contentLength is null)
        {
            return Results.Problem("Send the file with a Content-Length.", statusCode: StatusCodes.Status411LengthRequired);
        }

        if (contentLength > ImportRules.MaximumUploadBytes)
        {
            return Results.Problem(
                $"Import files are limited to {ImportRules.MaximumUploadBytes / (1024 * 1024)} MB.",
                statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        return null;
    }
}
