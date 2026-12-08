using System;
using System.Net;

namespace NuGetDependencyReviewer.Services
{
    public class GitHubApiException : Exception
    {
        public HttpStatusCode StatusCode { get; }

        public GitHubApiException(string message, HttpStatusCode statusCode, Exception? innerException = null)
            : base(message, innerException)
        {
            StatusCode = statusCode;
        }
    }

    public sealed class GitHubAuthenticationException : GitHubApiException
    {
        public GitHubAuthenticationException(string message, Exception? innerException = null)
            : base(message, HttpStatusCode.Unauthorized, innerException)
        {
        }
    }

    public sealed class GitHubPermissionException : GitHubApiException
    {
        public GitHubPermissionException(string message, Exception? innerException = null)
            : base(message, HttpStatusCode.Forbidden, innerException)
        {
        }
    }

    public sealed class GitHubRateLimitException : GitHubApiException
    {
        public DateTimeOffset? ResetAt { get; }

        public GitHubRateLimitException(
            string message,
            HttpStatusCode statusCode,
            DateTimeOffset? resetAt = null,
            Exception? innerException = null)
            : base(message, statusCode, innerException)
        {
            ResetAt = resetAt;
        }
    }

    public sealed class GitHubResourceNotFoundException : GitHubApiException
    {
        public GitHubResourceNotFoundException(string message, Exception? innerException = null)
            : base(message, HttpStatusCode.NotFound, innerException)
        {
        }
    }
}
