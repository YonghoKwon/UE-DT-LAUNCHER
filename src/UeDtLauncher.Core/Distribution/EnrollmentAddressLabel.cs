using System.Net;
using System.Net.Sockets;

namespace UeDtLauncher;

public static class EnrollmentAddressLabel
{
    public static bool IsIpv4(string value) => IPAddress.TryParse(value, out var address) &&
        address.AddressFamily == AddressFamily.InterNetwork && address.ToString() == value;
}
