using StripWolf.Server.Contracts.Komga;
using StripWolf.Server.Data.Sql;

namespace StripWolf.Server.Data.Repositories;

/// <summary>A user with the stored password hash (an opaque string; hashing and verification are the host's job)</summary>
public sealed record UserRecord(UserDto User, string PasswordHash)
{
    public bool IsAdmin => User.Roles.Contains(UserRoles.Admin);

    /// <summary>Random value that changes on every password change and on <see cref="UserRepository.RotateSecurityStampAsync"/>; session tokens are bound to it</summary>
    public string SecurityStamp { get; init; } = "";
}

/// <summary>An API key found by its hash</summary>
public sealed record ApiKeyMatch(string KeyId, UserRecord User);

/// <summary>Users, their roles, shared libraries, content restrictions and API keys</summary>
public sealed class UserRepository(Database database)
{
    /// <summary>Number of users (0 means the server can still be claimed)</summary>
    public Task<long> CountAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => session.Command("SELECT COUNT(*) FROM \"user\"").ScalarLong(), cancellationToken);
    }

    /// <summary>
    /// Creates a user (Komga's defaults: all libraries unless <c>sharedLibraries</c> says otherwise). Throws
    /// <see cref="DataConflictException"/> for an existing email and <see cref="ArgumentException"/> for an unknown role.
    /// </summary>
    public Task<UserDto> CreateAsync(UserCreationDto creation, string passwordHash, CancellationToken cancellationToken = default)
    {
        var roles = ValidRoles(creation.Roles);
        return database.WriteAsync(session =>
        {
            var exists = session.Command("SELECT 1 FROM \"user\" WHERE email = $e");
            exists.P("$e", creation.Email.Trim());
            if (exists.ExecuteScalar() is not null)
            {
                throw new DataConflictException("A user with this email already exists");
            }
            var id = Tsid.New();
            var now = session.Now();
            var age = creation.AgeRestriction is { Restriction: not "NONE" } a ? a : null;
            var insert = session.Command("""
                INSERT INTO "user" (id, email, password, shared_all_libraries, age_restriction, age_restriction_mode, created_date, last_modified_date, security_stamp)
                VALUES ($id, $e, $p, $all, $age, $mode, $now, $now, $stamp)
                """);
            insert.P("$id", id).P("$e", creation.Email.Trim()).P("$p", passwordHash).P("$all", creation.SharedLibraries?.All ?? true)
                .P("$age", age?.Age).P("$mode", age is null ? null : ValidRestriction(age.Restriction)).P("$now", now).P("$stamp", NewStamp());
            insert.ExecuteNonQuery();
            SetRoles(session, id, roles);
            SetLibraries(session, id, creation.SharedLibraries?.LibraryIds ?? []);
            SetLabels(session, id, true, creation.LabelsAllow ?? []);
            SetLabels(session, id, false, creation.LabelsExclude ?? []);
            return Get(session, "id", id)!.User;
        }, cancellationToken);
    }

    public Task<UserDto?> GetAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, "id", userId)?.User, cancellationToken);
    }

    /// <summary>A user with password hash by id</summary>
    public Task<UserRecord?> GetRecordAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, "id", userId), cancellationToken);
    }

    /// <summary>A user with password hash by email (case-insensitive)</summary>
    public Task<UserRecord?> FindByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, "email", email.Trim()), cancellationToken);
    }

    /// <summary>All users sorted by email</summary>
    public Task<List<UserDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var ids = new List<string>();
            using (var reader = session.Command("SELECT id FROM \"user\" ORDER BY email").ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }
            return ids.Select(id => Get(session, "id", id)!.User).ToList();
        }, cancellationToken);
    }

    /// <summary>Applies <c>PATCH /api/v2/users/{id}</c>; null when the user does not exist</summary>
    public Task<UserDto?> UpdateAsync(string userId, UserUpdateDto update, CancellationToken cancellationToken = default)
    {
        var roles = update.Roles.IsSet ? ValidRoles(update.Roles.Value ?? []) : null;
        if (update.AgeRestriction is { IsSet: true, Value: { Restriction: not "NONE" } r })
        {
            ValidRestriction(r.Restriction);
        }
        return database.WriteAsync(session =>
        {
            if (Get(session, "id", userId) is null)
            {
                return null;
            }
            var now = session.Now();
            if (update.AgeRestriction.IsSet)
            {
                var age = update.AgeRestriction.Value is { Restriction: not "NONE" } a ? a : null;
                var command = session.Command("UPDATE \"user\" SET age_restriction = $age, age_restriction_mode = $mode WHERE id = $id");
                command.P("$age", age?.Age).P("$mode", age?.Restriction).P("$id", userId);
                command.ExecuteNonQuery();
            }
            if (roles is not null)
            {
                SetRoles(session, userId, roles);
            }
            if (update.SharedLibraries.IsSet)
            {
                var shared = update.SharedLibraries.Value;
                var command = session.Command("UPDATE \"user\" SET shared_all_libraries = $all WHERE id = $id");
                command.P("$all", shared?.All ?? true).P("$id", userId);
                command.ExecuteNonQuery();
                SetLibraries(session, userId, shared?.LibraryIds ?? []);
            }
            if (update.LabelsAllow.IsSet)
            {
                SetLabels(session, userId, true, update.LabelsAllow.Value ?? []);
            }
            if (update.LabelsExclude.IsSet)
            {
                SetLabels(session, userId, false, update.LabelsExclude.Value ?? []);
            }
            var touch = session.Command("UPDATE \"user\" SET last_modified_date = $now WHERE id = $id");
            touch.P("$now", now).P("$id", userId);
            touch.ExecuteNonQuery();
            return Get(session, "id", userId)!.User;
        }, cancellationToken);
    }

    /// <summary>Replaces the password hash; false when the user does not exist</summary>
    public Task<bool> UpdatePasswordAsync(string userId, string passwordHash, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE \"user\" SET password = $p, security_stamp = $stamp, last_modified_date = $now WHERE id = $id");
            command.P("$p", passwordHash).P("$stamp", NewStamp()).P("$now", session.Now()).P("$id", userId);
            var changed = command.ExecuteNonQuery() > 0;
            PairingRepository.DeletePending(session, userId);
            return changed;
        }, cancellationToken);
    }

    /// <summary>Gives the user a new security stamp (signs out every browser session); false when the user does not exist</summary>
    public Task<bool> RotateSecurityStampAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("UPDATE \"user\" SET security_stamp = $stamp WHERE id = $id");
            command.P("$stamp", NewStamp()).P("$id", userId);
            var changed = command.ExecuteNonQuery() > 0;
            PairingRepository.DeletePending(session, userId);
            return changed;
        }, cancellationToken);
    }

    private static string NewStamp() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>Deletes a user with their progress and API keys; false when the user does not exist</summary>
    public Task<bool> DeleteAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM \"user\" WHERE id = $id");
            command.P("$id", userId);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>What the user may see (null when the user does not exist)</summary>
    public Task<LibraryAccess?> GetAccessAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session => Get(session, "id", userId) is { } user ? ToAccess(user.User) : null, cancellationToken);
    }

    /// <summary>Builds the access of a user DTO (shared libraries and content restrictions)</summary>
    public static LibraryAccess ToAccess(UserDto user)
    {
        var restrictions = new ContentRestrictions(
            user.AgeRestriction?.Age,
            user.AgeRestriction?.Restriction == "ALLOW_ONLY",
            user.LabelsAllow,
            user.LabelsExclude);
        if (user.SharedAllLibraries)
        {
            return restrictions.IsRestricted ? LibraryAccess.AllRestricted(restrictions) : LibraryAccess.All;
        }
        return LibraryAccess.Only(user.SharedLibrariesIds, restrictions);
    }

    /// <summary>Stores a new API key (only its hash). The returned DTO has an empty <c>key</c>: the host puts the secret in it once.</summary>
    public Task<ApiKeyDto> CreateApiKeyAsync(string userId, string keyHash, string comment, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var exists = session.Command("SELECT 1 FROM api_key WHERE user_id = $u AND comment = $c");
            exists.P("$u", userId).P("$c", comment.Trim());
            if (exists.ExecuteScalar() is not null)
            {
                throw new DataConflictException("An API key with this comment already exists");
            }
            var id = Tsid.New();
            var now = session.Now();
            var command = session.Command("""
                INSERT INTO api_key (id, user_id, key_hash, comment, created_date, last_modified_date) VALUES ($id, $u, $h, $c, $now, $now)
                """);
            command.P("$id", id).P("$u", userId).P("$h", keyHash).P("$c", comment.Trim()).P("$now", now);
            command.ExecuteNonQuery();
            return new ApiKeyDto { Id = id, UserId = userId, Key = "", Comment = comment.Trim(), CreatedDate = now, LastModifiedDate = now };
        }, cancellationToken);
    }

    /// <summary>The user's API keys with the key redacted (<c>******</c>), newest first</summary>
    public Task<List<ApiKeyDto>> ListApiKeysAsync(string userId, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT id, comment, created_date, last_modified_date, last_used_date FROM api_key WHERE user_id = $u ORDER BY created_date DESC");
            command.P("$u", userId);
            var list = new List<ApiKeyDto>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new ApiKeyDto
                {
                    Id = reader.GetString(0),
                    UserId = userId,
                    Key = "******",
                    Comment = reader.GetString(1),
                    CreatedDate = reader.Time(2),
                    LastModifiedDate = reader.Time(3),
                    LastUsedDate = reader.IsDBNull(4) ? null : reader.Time(4),
                });
            }
            return list;
        }, cancellationToken);
    }

    /// <summary>Deletes one of the user's API keys; false when it is not theirs or does not exist</summary>
    public Task<bool> DeleteApiKeyAsync(string userId, string keyId, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var command = session.Command("DELETE FROM api_key WHERE id = $id AND user_id = $u");
            command.P("$id", keyId).P("$u", userId);
            return command.ExecuteNonQuery() > 0;
        }, cancellationToken);
    }

    /// <summary>The user owning the key with this hash, null when none</summary>
    public Task<ApiKeyMatch?> FindByApiKeyHashAsync(string keyHash, CancellationToken cancellationToken = default)
    {
        return database.ReadAsync(session =>
        {
            var command = session.Command("SELECT id, user_id FROM api_key WHERE key_hash = $h");
            command.P("$h", keyHash);
            string keyId;
            string userId;
            using (var reader = command.ExecuteReader())
            {
                if (!reader.Read())
                {
                    return null;
                }
                keyId = reader.GetString(0);
                userId = reader.GetString(1);
            }
            return Get(session, "id", userId) is { } user ? new ApiKeyMatch(keyId, user) : null;
        }, cancellationToken);
    }

    /// <summary>
    /// Records that a key was used, at most once per <paramref name="granularity"/> (default 1 hour), so calling it on every
    /// request costs one cheap UPDATE that usually matches nothing. Do it outside the request path if possible.
    /// </summary>
    public Task TouchApiKeyAsync(string keyId, TimeSpan? granularity = null, CancellationToken cancellationToken = default)
    {
        return database.WriteAsync(session =>
        {
            var now = session.Now();
            var command = session.Command("UPDATE api_key SET last_used_date = $now WHERE id = $id AND (last_used_date IS NULL OR last_used_date < $threshold)");
            command.P("$now", now).P("$id", keyId).P("$threshold", now - (granularity ?? TimeSpan.FromHours(1)));
            command.ExecuteNonQuery();
        }, cancellationToken);
    }

    private static UserRecord? Get(DbSession session, string column, string value)
    {
        var command = session.Command(column == "id"
            ? "SELECT id, email, password, shared_all_libraries, age_restriction, age_restriction_mode, security_stamp FROM \"user\" WHERE id = $v"
            : "SELECT id, email, password, shared_all_libraries, age_restriction, age_restriction_mode, security_stamp FROM \"user\" WHERE email = $v");
        command.P("$v", value);
        string id, email, password, mode, stamp;
        bool all;
        int? age;
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }
            id = reader.GetString(0);
            email = reader.GetString(1);
            password = reader.GetString(2);
            all = reader.Bool(3);
            age = reader.IntOrNull(4);
            mode = reader.Str(5);
            stamp = reader.Str(6);
        }
        var children = session.Command("""
            SELECT 0, role FROM user_role WHERE user_id = $id
            UNION ALL SELECT 1, library_id FROM user_library WHERE user_id = $id
            UNION ALL SELECT 2 + (1 - allow), label FROM user_sharing WHERE user_id = $id
            ORDER BY 1, 2
            """);
        children.P("$id", id);
        var roles = new List<string>();
        var libraries = new List<string>();
        var allow = new List<string>();
        var exclude = new List<string>();
        using (var reader = children.ExecuteReader())
        {
            while (reader.Read())
            {
                (reader.GetInt32(0) switch { 0 => roles, 1 => libraries, 2 => allow, _ => exclude }).Add(reader.GetString(1));
            }
        }
        roles.Add(UserRoles.User);
        return new UserRecord(new UserDto
        {
            Id = id,
            Email = email,
            Roles = roles,
            SharedAllLibraries = all,
            SharedLibrariesIds = libraries,
            LabelsAllow = allow,
            LabelsExclude = exclude,
            AgeRestriction = age is { } a && mode.Length > 0 ? new AgeRestrictionDto(a, mode) : null,
        }, password) { SecurityStamp = stamp };
    }

    private static List<string> ValidRoles(IEnumerable<string> roles)
    {
        var valid = new List<string>();
        foreach (var role in roles)
        {
            var upper = role.Trim().ToUpperInvariant();
            if (upper == UserRoles.User)
            {
                continue;
            }
            if (!UserRoles.Assignable.Contains(upper))
            {
                throw new ArgumentException($"Unknown role '{role}'");
            }
            if (!valid.Contains(upper))
            {
                valid.Add(upper);
            }
        }
        return valid;
    }

    private static string ValidRestriction(string restriction) => restriction is "ALLOW_ONLY" or "EXCLUDE"
        ? restriction
        : throw new ArgumentException("ageRestriction.restriction must be ALLOW_ONLY, EXCLUDE or NONE");

    private static void SetRoles(DbSession session, string userId, IEnumerable<string> roles)
    {
        var delete = session.Command("DELETE FROM user_role WHERE user_id = $u");
        delete.P("$u", userId);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT OR IGNORE INTO user_role (user_id, role) VALUES ($u, $r)");
        foreach (var role in roles)
        {
            insert.Parameters.Clear();
            insert.P("$u", userId).P("$r", role);
            insert.ExecuteNonQuery();
        }
    }

    private static void SetLibraries(DbSession session, string userId, IEnumerable<string> libraryIds)
    {
        var delete = session.Command("DELETE FROM user_library WHERE user_id = $u");
        delete.P("$u", userId);
        delete.ExecuteNonQuery();
        // unknown library ids are ignored
        var insert = session.Command("INSERT OR IGNORE INTO user_library (user_id, library_id) SELECT $u, id FROM library WHERE id = $l");
        foreach (var libraryId in libraryIds)
        {
            insert.Parameters.Clear();
            insert.P("$u", userId).P("$l", libraryId);
            insert.ExecuteNonQuery();
        }
    }

    private static void SetLabels(DbSession session, string userId, bool allow, IEnumerable<string> labels)
    {
        var delete = session.Command("DELETE FROM user_sharing WHERE user_id = $u AND allow = $a");
        delete.P("$u", userId).P("$a", allow);
        delete.ExecuteNonQuery();
        var insert = session.Command("INSERT OR IGNORE INTO user_sharing (user_id, allow, label) VALUES ($u, $a, $l)");
        foreach (var label in labels)
        {
            if (string.IsNullOrWhiteSpace(label))
            {
                continue;
            }
            insert.Parameters.Clear();
            insert.P("$u", userId).P("$a", allow).P("$l", label.Trim());
            insert.ExecuteNonQuery();
        }
    }
}
