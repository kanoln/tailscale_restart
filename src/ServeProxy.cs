using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

// Local programs can send the same HTTP headers as Serve. Before trusting them for
// privileged operations, check the client side of this exact IPv4 loopback connection.
static class ServeProxy
{
    const int AfInet = 2, OwnerPidConnections = 4, Established = 5, InsufficientBuffer = 122;
    const int QueryLimitedInformation = 0x1000, TokenQuery = 8;

    [DllImport("iphlpapi.dll")]
    static extern int GetExtendedTcpTable([Out] byte[]? buffer, ref int size, bool sort,
        int family, int tableClass, int reserved);

    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(int access, bool inherit, int pid);

    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(SafeProcessHandle process, int access, out SafeAccessTokenHandle token);

    [StructLayout(LayoutKind.Sequential)]
    struct TcpRow
    {
        public int State, LocalAddress, LocalPort, RemoteAddress, RemotePort, Pid;
    }

    public static bool IsTailscale(ConnectionInfo connection)
    {
        if (!IPAddress.Loopback.Equals(connection.RemoteIpAddress) ||
            !IPAddress.Loopback.Equals(connection.LocalIpAddress)) return false;
        int size = 0;
        byte[]? table = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var error = GetExtendedTcpTable(table, ref size, false, AfInet, OwnerPidConnections, 0);
            if (error == InsufficientBuffer)
            {
                table = new byte[size];
                continue;
            }
            if (error != 0 || table == null) return false;
            int loopback = BitConverter.ToInt32(IPAddress.Loopback.GetAddressBytes());
            var rows = MemoryMarshal.Cast<byte, TcpRow>(table.AsSpan(sizeof(int)));
            foreach (var row in rows[..BitConverter.ToInt32(table)])
            {
                if (row.State != Established || row.LocalAddress != loopback || row.RemoteAddress != loopback ||
                    BinaryPrimitives.ReverseEndianness((ushort)row.LocalPort) != connection.RemotePort ||
                    BinaryPrimitives.ReverseEndianness((ushort)row.RemotePort) != connection.LocalPort) continue;
                return IsDaemon(row.Pid);
            }
            break;
        }
        return false;
    }

    static bool IsDaemon(int pid)
    {
        // On Windows the service can delegate Serve connections to a tailscaled worker.
        using var handle = OpenProcess(QueryLimitedInformation, false, pid);
        if (handle.IsInvalid || !OpenProcessToken(handle, TokenQuery, out var token)) return false;
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
        {
            if (!identity.IsSystem) return false;
            try
            {
                using var process = Process.GetProcessById(pid);
                return process.ProcessName.Equals("tailscaled", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { return false; }
        }
    }
}
