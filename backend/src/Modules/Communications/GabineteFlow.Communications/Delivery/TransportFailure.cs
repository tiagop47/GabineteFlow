using System.Net.Sockets;

namespace GabineteFlow.Communications;

/// <summary>Whether a failed HTTP call certainly sent nothing. Only failures before a connection existed qualify
/// (name resolution, refused or unreachable, TLS handshake — the body leaves after it). A connection reset is the
/// same error type but may come after the request arrived, so anything else counts as an unknown outcome.</summary>
internal static class TransportFailure
{
    public static bool NothingLeft(HttpRequestException ex)
    {
        return ex.HttpRequestError
                is HttpRequestError.NameResolutionError
                    or HttpRequestError.SecureConnectionError
            || (
                ex.HttpRequestError == HttpRequestError.ConnectionError
                && ex.InnerException
                    is SocketException
                    {
                        SocketErrorCode: SocketError.ConnectionRefused
                            or SocketError.HostUnreachable
                            or SocketError.NetworkUnreachable
                            or SocketError.AddressNotAvailable
                            or SocketError.HostNotFound
                    }
            );
    }
}
