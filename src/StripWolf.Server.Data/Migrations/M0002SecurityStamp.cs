namespace StripWolf.Server.Data.Migrations;

/// <summary>
/// A per-user security stamp: browser session tokens embed (a MAC of) it, so rotating it signs the user out everywhere.
/// Existing users get a random stamp.
/// </summary>
internal static class M0002SecurityStamp
{
    public static readonly Migration Migration = new(2, "security_stamp", """
        ALTER TABLE "user" ADD COLUMN security_stamp TEXT NOT NULL DEFAULT '';
        UPDATE "user" SET security_stamp = lower(hex(randomblob(16)));
        """);
}
