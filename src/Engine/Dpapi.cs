using System;
using System.Security.Cryptography;
using System.Text;

namespace FileChanger;

/// <summary>
/// Encrypts the saved login password with Windows DPAPI (CurrentUser scope) rather than
/// storing it in plain text in changer_options.txt. Only decryptable by the same Windows
/// account on the same machine - if the option file is copied elsewhere, the password is
/// unrecoverable there, which is the point.
/// </summary>
public static class Dpapi
{
	public static string Protect(string plaintext)
	{
		if (string.IsNullOrEmpty(plaintext))
			return "";

		try
		{
			byte[] data = Encoding.UTF8.GetBytes(plaintext);
			byte[] protectedData = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
			return Convert.ToBase64String(protectedData);
		}
		catch (Exception)
		{
			return "";
		}
	}

	public static string Unprotect(string protectedBase64)
	{
		if (string.IsNullOrEmpty(protectedBase64))
			return "";

		try
		{
			byte[] protectedData = Convert.FromBase64String(protectedBase64);
			byte[] data = ProtectedData.Unprotect(protectedData, null, DataProtectionScope.CurrentUser);
			return Encoding.UTF8.GetString(data);
		}
		catch (Exception)
		{
			// wrong user/machine, corrupted blob, or the option was hand-edited - a failed
			// decrypt should look like "no password saved", not throw
			return "";
		}
	}
}
