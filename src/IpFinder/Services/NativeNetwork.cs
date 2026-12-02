using System.ComponentModel;
using System.Net;
using System.Runtime.InteropServices;

namespace IpFinder.Services;

internal static partial class NativeNetwork
{
    [DllImport("iphlpapi.dll", SetLastError = true)]
    internal static extern uint AddIPAddress(uint address, uint mask, uint index, out uint context, out uint instance);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    internal static extern uint DeleteIPAddress(uint context);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint SendARP(uint destination, uint source, [Out] byte[] mac, ref uint length);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern IntPtr IcmpCreateFile();
    [DllImport("iphlpapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IcmpCloseHandle(IntPtr handle);
    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint IcmpSendEcho2Ex(IntPtr handle, IntPtr evt, IntPtr routine, IntPtr context,
        uint source, uint destination, byte[] request, ushort length, IntPtr options, IntPtr reply, uint replySize, uint timeout);

    internal static uint NativeAddress(string address) => BitConverter.ToUInt32(IPAddress.Parse(address).GetAddressBytes());
    internal static string? Arp(string source, string destination)
    {
        var mac = new byte[8];
        uint length = (uint)mac.Length;
        uint result = SendARP(NativeAddress(destination), NativeAddress(source), mac, ref length);
        return result == 0 && length is > 0 and <= 8 ? string.Join("-", mac.Take((int)length).Select(b => b.ToString("X2"))) : null;
    }

    internal static long? Echo(string source, string destination, int timeout = 700)
    {
        var handle = IcmpCreateFile();
        if (handle == new IntPtr(-1)) throw new Win32Exception(Marshal.GetLastWin32Error(), "ICMP 핸들을 만들 수 없습니다.");
        var buffer = Marshal.AllocHGlobal(512);
        try
        {
            uint replies = IcmpSendEcho2Ex(handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero,
                NativeAddress(source), NativeAddress(destination), new byte[] { 73, 80, 70, 105, 110, 100, 101, 114 }, 8, IntPtr.Zero, buffer, 512, (uint)timeout);
            // The first three DWORDs of ICMP_ECHO_REPLY are architecture independent.
            if (replies > 0 && Marshal.ReadInt32(buffer, 4) == 0 && unchecked((uint)Marshal.ReadInt32(buffer)) == NativeAddress(destination))
                return unchecked((uint)Marshal.ReadInt32(buffer, 8));
            int error = Marshal.GetLastWin32Error();
            if (replies == 0 && error is 5 or 6 or 50 or 87 or 8)
                throw new Win32Exception(error, "ICMP 검색을 실행할 수 없습니다.");
            return null;
        }
        finally { Marshal.FreeHGlobal(buffer); IcmpCloseHandle(handle); }
    }
}
