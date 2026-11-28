using BurhanNexus.HMS.Core.Abstractions;
using BurhanNexus.HMS.Core.Domain;
using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Persistence;
using BurhanNexus.HMS.Infrastructure.Security;
using BurhanNexus.HMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace BurhanNexus.HMS.Infrastructure.Patients;

/// <summary>Update 20: the login account linked to a doctor (null when the doctor has none).</summary>
public sealed record DoctorLogin(int UserId, string Username, bool IsActive, DateTime? LastLoginUtc, bool MustChangePassword);

public sealed record DoctorSetupRow(Doctor Doctor, DoctorLogin? Login, bool HasPhoto, int Consultations);

public interface IDoctorSetupService
{
    Task<IReadOnlyList<DoctorSetupRow>> ListAsync(CancellationToken ct = default);
    Task<DoctorSetupRow?> GetAsync(int doctorId, CancellationToken ct = default);
    /// <summary>The doctor linked to a login (null for ordinary staff).</summary>
    Task<Doctor?> DoctorOfUserAsync(int userId, CancellationToken ct = default);
    Task<ServiceResult<int>> CreateLoginAsync(int doctorId, string username, string password, bool mustChangePassword, CancellationToken ct = default);
    Task<ServiceResult> ResetPasswordAsync(int doctorId, string password, bool mustChangePassword, CancellationToken ct = default);
    Task<ServiceResult> SetLoginActiveAsync(int doctorId, bool active, CancellationToken ct = default);
    /// <summary>The restricted "Doctor" responsibility (created with <see cref="DoctorRolePermissions.Keys"/> when it does not exist yet).</summary>
    Task<int> EnsureDoctorRoleAsync(CancellationToken ct = default);
    Task<ServiceResult> SavePhotoAsync(int doctorId, byte[]? data, string? contentType, CancellationToken ct = default);
    Task<DoctorPhoto?> PhotoAsync(int doctorId, CancellationToken ct = default);
}

/// <summary>
/// Update 20: Doctor's Setup – every doctor may get one login (created only by the Hospital Admin, never by the doctor himself).
/// The login is an ordinary HMS user holding the restricted "Doctor" responsibility, linked to the doctor record (Doctor.UserId).
/// </summary>
public sealed class DoctorSetupService : IDoctorSetupService
{
    public const string DoctorRoleName = "Doctor";
    public const int MaxPhotoBytes = 512 * 1024;
    private static readonly string[] PhotoTypes = { "image/png", "image/jpeg", "image/webp" };

    private readonly HmsDbContext _db;
    private readonly IUserService _users;
    private readonly IPermissionService _permissions;
    private readonly IAuditService _audit;
    private readonly IRequestContext _ctx;
    private readonly TimeProvider _time;

    public DoctorSetupService(HmsDbContext db, IUserService users, IPermissionService permissions, IAuditService audit, IRequestContext ctx, TimeProvider time)
    {
        _db = db;
        _users = users;
        _permissions = permissions;
        _audit = audit;
        _ctx = ctx;
        _time = time;
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    public async Task<IReadOnlyList<DoctorSetupRow>> ListAsync(CancellationToken ct = default)
    {
        var doctors = await _db.Doctors.AsNoTracking().Include(d => d.Department).OrderBy(d => d.Name).ToListAsync(ct);
        var userIds = doctors.Where(d => d.UserId != null).Select(d => d.UserId!.Value).ToList();
        var logins = await LoginsAsync(userIds, ct);
        var photos = (await _db.DoctorPhotos.AsNoTracking().Select(p => p.DoctorId).ToListAsync(ct)).ToHashSet();
        var counts = await _db.Consultations.AsNoTracking().GroupBy(c => c.DoctorId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct);
        return doctors.Select(d => new DoctorSetupRow(d, d.UserId is int u ? logins.GetValueOrDefault(u) : null, photos.Contains(d.Id), counts.GetValueOrDefault(d.Id))).ToList();
    }

    public async Task<DoctorSetupRow?> GetAsync(int doctorId, CancellationToken ct = default)
    {
        var d = await _db.Doctors.AsNoTracking().Include(x => x.Department).FirstOrDefaultAsync(x => x.Id == doctorId, ct);
        if (d is null) return null;
        var login = d.UserId is int u ? (await LoginsAsync(new List<int> { u }, ct)).GetValueOrDefault(u) : null;
        return new DoctorSetupRow(d, login, await _db.DoctorPhotos.AnyAsync(p => p.DoctorId == doctorId, ct),
            await _db.Consultations.CountAsync(c => c.DoctorId == doctorId, ct));
    }

    private async Task<Dictionary<int, DoctorLogin>> LoginsAsync(List<int> userIds, CancellationToken ct) =>
        await _db.Users.AsNoTracking().Where(u => userIds.Contains(u.Id))
            .Select(u => new DoctorLogin(u.Id, u.Username, u.IsActive, u.LastLoginUtc, u.Credential != null && u.Credential.MustChangePassword))
            .ToDictionaryAsync(l => l.UserId, ct);

    public Task<Doctor?> DoctorOfUserAsync(int userId, CancellationToken ct = default) =>
        _db.Doctors.AsNoTracking().Include(d => d.Department).FirstOrDefaultAsync(d => d.UserId == userId, ct);

    /// <summary>Only the Hospital Admin (holder of "Manage Doctor Login Accounts" and "Create Users") manages doctor logins.</summary>
    private async Task<ServiceResult?> DenyAsync(CancellationToken ct)
    {
        if (_ctx.UserId is not int me) return ServiceResult.Fail("Not signed in.");
        var mine = await _permissions.GetEffectivePermissionsAsync(me, ct);
        if (!mine.Contains(Perm.DoctorsManageLogins) || !mine.Contains(Perm.UsersAdd))
            return ServiceResult.Fail("Only the Hospital Admin can manage doctor login accounts.");
        if (await _db.Doctors.AnyAsync(d => d.UserId == me, ct))
            return ServiceResult.Fail("Doctor accounts cannot manage doctor logins.");
        return null;
    }

    public async Task<ServiceResult<int>> CreateLoginAsync(int doctorId, string username, string password, bool mustChangePassword, CancellationToken ct = default)
    {
        if (await DenyAsync(ct) is { } deny) return ServiceResult<int>.Fail(deny.Errors.ToArray());
        var doctor = await _db.Doctors.FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return ServiceResult<int>.Fail("Doctor not found.");
        if (!doctor.IsActive) return ServiceResult<int>.Fail("Activate the doctor before creating his login.");
        if (doctor.UserId is int existing && await _db.Users.AnyAsync(u => u.Id == existing, ct))
            return ServiceResult<int>.Fail("This doctor already has a login account. Reset its password or activate it instead.");

        var created = await _users.CreateAsync(new UserInput
        {
            FullName = doctor.Name, Username = (username ?? "").Trim(), Designation = doctor.Designation ?? "Doctor",
            ContactNumber = doctor.ContactNumber, Email = doctor.Email
        }, password ?? "", mustChangePassword, doctor.DepartmentId is int dep && await _db.Departments.AnyAsync(x => x.Id == dep && x.IsActive, ct) ? new[] { dep } : Array.Empty<int>(), ct);
        if (!created.Succeeded) return created;
        var userId = created.Value;
        var role = await EnsureDoctorRoleAsync(ct);
        var roles = await _users.SetRolesAsync(userId, new[] { role }, ct);
        if (!roles.Succeeded) return ServiceResult<int>.Fail(roles.Errors.ToArray());
        doctor = await _db.Doctors.FirstAsync(d => d.Id == doctorId, ct);
        doctor.UserId = userId;
        doctor.UpdatedUtc = Now;
        _audit.Add(AuditActions.DoctorLoginCreated, "Doctor", doctor.Id.ToString(), $"Login '{username!.Trim()}' created for doctor '{doctor.Name}' (responsibility: {DoctorRoleName})",
            newValues: new { UserId = userId, Username = username.Trim(), MustChangePassword = mustChangePassword });
        try { await _db.SaveChangesAsync(ct); }
        catch (DbUpdateException) { return ServiceResult<int>.Fail("This login is already linked to another doctor."); }
        return ServiceResult<int>.Ok(userId);
    }

    private async Task<(Doctor? Doctor, ServiceResult? Error)> WithLoginAsync(int doctorId, CancellationToken ct)
    {
        if (await DenyAsync(ct) is { } deny) return (null, deny);
        var doctor = await _db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.Id == doctorId, ct);
        if (doctor is null) return (null, ServiceResult.Fail("Doctor not found."));
        if (doctor.UserId is null) return (null, ServiceResult.Fail("This doctor has no login account yet."));
        return (doctor, null);
    }

    public async Task<ServiceResult> ResetPasswordAsync(int doctorId, string password, bool mustChangePassword, CancellationToken ct = default)
    {
        var (doctor, error) = await WithLoginAsync(doctorId, ct);
        if (error is not null) return error;
        var r = await _users.ResetPasswordAsync(doctor!.UserId!.Value, password ?? "", mustChangePassword, ct);
        if (r.Succeeded) await _audit.LogAsync(AuditActions.DoctorLoginChanged, "Doctor", doctor.Id.ToString(), $"Password of doctor '{doctor.Name}' reset", ct: ct);
        return r;
    }

    public async Task<ServiceResult> SetLoginActiveAsync(int doctorId, bool active, CancellationToken ct = default)
    {
        var (doctor, error) = await WithLoginAsync(doctorId, ct);
        if (error is not null) return error;
        var r = await _users.SetActiveAsync(doctor!.UserId!.Value, active, ct);
        if (r.Succeeded) await _audit.LogAsync(AuditActions.DoctorLoginChanged, "Doctor", doctor.Id.ToString(), $"Login of doctor '{doctor.Name}' {(active ? "activated" : "deactivated")}", ct: ct);
        return r;
    }

    public async Task<int> EnsureDoctorRoleAsync(CancellationToken ct = default)
    {
        var role = await _db.Roles.FirstOrDefaultAsync(r => r.Name == DoctorRoleName, ct);
        if (role is not null) return role.Id;
        var now = Now;
        role = new Role
        {
            Name = DoctorRoleName, IsActive = true, CreatedUtc = now, UpdatedUtc = now,
            Description = "Doctor login (Update 20): patient records, medical history, lab / X-ray / ultrasound reports, own consultations and prescriptions. No registration, bookings, payments, finance, stock, staff or settings."
        };
        var ids = await _db.Permissions.Where(p => DoctorRolePermissions.Keys.Contains(p.Key)).Select(p => p.Id).ToListAsync(ct);
        foreach (var id in ids) role.Permissions.Add(new RolePermission { PermissionId = id });
        _db.Roles.Add(role);
        _audit.Add(AuditActions.RoleCreated, "Role", null, $"Responsibility '{DoctorRoleName}' created for doctor logins", newValues: new { Permissions = DoctorRolePermissions.Keys });
        await _db.SaveChangesAsync(ct);
        return role.Id;
    }

    public async Task<ServiceResult> SavePhotoAsync(int doctorId, byte[]? data, string? contentType, CancellationToken ct = default)
    {
        if (!await _db.Doctors.AnyAsync(d => d.Id == doctorId, ct)) return ServiceResult.Fail("Doctor not found.");
        var photo = await _db.DoctorPhotos.FirstOrDefaultAsync(p => p.DoctorId == doctorId, ct);
        if (data is null || data.Length == 0)
        {
            if (photo is null) return ServiceResult.Ok();
            _db.DoctorPhotos.Remove(photo);
        }
        else
        {
            if (data.Length > MaxPhotoBytes) return ServiceResult.Fail("The picture is too large (max 512 KB).");
            var type = Sniff(data);
            if (type is null || !PhotoTypes.Contains(type)) return ServiceResult.Fail("Upload a PNG, JPEG or WebP picture.");
            if (photo is null) { photo = new DoctorPhoto { DoctorId = doctorId }; _db.DoctorPhotos.Add(photo); }
            photo.Data = data;
            photo.ContentType = type;
            photo.UpdatedUtc = Now;
        }
        _audit.Add(AuditActions.DoctorPhotoChanged, "Doctor", doctorId.ToString(), data is null || data.Length == 0 ? "Profile picture removed" : "Profile picture changed");
        await _db.SaveChangesAsync(ct);
        return ServiceResult.Ok();
    }

    /// <summary>The real image type from the file's first bytes (the browser-supplied type is not trusted).</summary>
    private static string? Sniff(byte[] b)
    {
        if (b.Length > 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47) return "image/png";
        if (b.Length > 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length > 12 && b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F' && b[8] == 'W' && b[9] == 'E' && b[10] == 'B' && b[11] == 'P') return "image/webp";
        return null;
    }

    public Task<DoctorPhoto?> PhotoAsync(int doctorId, CancellationToken ct = default) =>
        _db.DoctorPhotos.AsNoTracking().FirstOrDefaultAsync(p => p.DoctorId == doctorId, ct);
}
