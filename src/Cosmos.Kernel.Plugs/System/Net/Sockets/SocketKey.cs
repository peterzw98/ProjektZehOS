using System.Runtime.CompilerServices;

namespace Cosmos.Kernel.Plugs.System.Net.Sockets;

/// <summary>
/// Key under which <c>SocketPlug</c> keeps the state of one socket.
/// </summary>
/// <remarks>
/// The key is the full 64-bit address of the socket object. The kernel's GC
/// never moves an object, so the address stays the same for the socket's
/// lifetime, and no two live objects share one. RuntimeHelpers.GetHashCode is
/// not available on bare metal. The key used to be only the low 32 bits of the
/// address; since the page allocator also hands out memory above 4 GiB, an
/// object below and one above 4 GiB could get the same key and swap their
/// connections (ZehOS #1037).
///
/// A socket that is never closed leaves its entries behind, and a later socket
/// at the same address would find them. That is as before; only a per-socket
/// handle stored in the socket itself would avoid it.
/// </remarks>
public static class SocketKey
{
    public static unsafe nint Of(object socket) => *(nint*)Unsafe.AsPointer(ref socket);
}
