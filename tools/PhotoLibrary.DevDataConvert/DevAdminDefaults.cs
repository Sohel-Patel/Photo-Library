namespace PhotoLibrary.DevDataConvert;

/// <summary>
/// The default name of the dev ADMIN (the variable PL_DEV_ADMIN_USER). The dev MEMBER (PL_DEV_USER) is a different account: it is
/// the old dev user "devadmin", which owns the photos of the dev library and cannot be renamed (its library folder is named after it).
/// The visual checks (<c>DevCredentials.DefaultAdminUserName</c>) must use the same default: a test compares the two.
/// </summary>
public static class DevAdminDefaults
{
    public const string AdminUserName = "dev-server-admin";
}
