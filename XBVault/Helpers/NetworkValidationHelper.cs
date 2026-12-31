using System;
using System.Net;

namespace XBVault.Helpers;

public static class NetworkValidationHelper
{
    public static string ValidateAddress(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return Loc.T("NetworkValidation.AddressRequired");

        var trimmed = address.Trim();

        if (IPAddress.TryParse(trimmed, out _))
            return string.Empty;

        if (trimmed.Contains(':'))
        {
            var parts = trimmed.Split(':', 2);
            if (parts.Length == 2 && int.TryParse(parts[1], out _))
                return Loc.T("NetworkValidation.AddressContainsPort");
            return Loc.T("NetworkValidation.InvalidAddressFormat");
        }

        if (Uri.CheckHostName(trimmed) != UriHostNameType.Unknown)
            return string.Empty;

        return Loc.T("NetworkValidation.InvalidAddress");
    }

    public static string ValidatePort(string? port)
    {
        if (string.IsNullOrWhiteSpace(port))
            return Loc.T("NetworkValidation.PortRequired");

        if (!int.TryParse(port, out var portVal) || portVal < 1 || portVal > 65535)
            return Loc.T("NetworkValidation.PortRange");

        return string.Empty;
    }
}
