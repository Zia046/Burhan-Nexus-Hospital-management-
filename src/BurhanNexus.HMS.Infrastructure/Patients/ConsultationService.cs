using BurhanNexus.HMS.Core.Abstractions;
using BurhanNexus.HMS.Core.Domain;
using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Persistence;
using BurhanNexus.HMS.Infrastructure.Security;
using BurhanNexus.HMS.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;

namespace BurhanNexus.HMS.Infrastructure.Patients;

public sealed class ConsultationInput
{
    public long PatientId { get; set; }
    public long? AppointmentId { get; set; }
    public long? EncounterId { get; set; }
    public string? Complaint { get; set; }
    public string? Diagnosis { get; set; }
    public string? TreatmentNotes { get; set; }
    public string? Prescription { get; set; }
    public DateOnly? FollowUpDate { get; set; }
    public string? FollowUpAdvice { get; set; }
    /// <summary>Optional Disease Master entry recorded in the patient's disease history.</summary>
    public string? DiseaseName { get; set; }
}

public sealed class ConsultationQuery
{
    public int? DoctorId { get; set; }
    public long? PatientId { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }
    public string? Search { get; set; }
    public int Take { get; set; } = 200;
}

public sealed record ConsultationNoteRow(long Id, string Number, DateOnly Date, int DoctorId, string DoctorName, long PatientId, string PatientNumber, string PatientName,
    string Diagnosis, string? Prescription, string? TreatmentNotes, DateOnly? FollowUpDate, int Revision);

/// <summary>Who may see / change consultations: a doctor sees and edits his own; "View All Doctors' Consultations" sees every doctor's.</summary>
public sealed record ConsultationAccess(Doctor? OwnDoctor, bool CanConsult, bool CanPrint, bool CanViewAll)
{
    /// <summary>A treating doctor may read a patient's earlier consultations (medical history); the doctor-wise lists stay own-only.</summary>
    public bool CanView(Consultation c) => CanViewAll || CanConsult || OwnDoctor?.Id == c.DoctorId;
    /// <summary>Prescriptions are printed by their own doctor (or by staff allowed to see every doctor's consultations).</summary>
    public bool CanPrintThis(Consultation c) => CanPrint && (OwnDoctor?.Id == c.DoctorId || CanViewAll);
    public bool CanEdit(Consultation c) => CanConsult && OwnDoctor is { IsActive: true } d && d.Id == c.DoctorId;
}

public interface IConsultationService
{
    Task<ConsultationAccess> AccessAsync(CancellationToken ct = default);
    Task<ServiceResult<long>> SaveAsync(long? id, ConsultationInput input, string? reason, uint? rowVersion, CancellationToken ct = default);
    Task<Consultation?> GetAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<ConsultationRevision>> RevisionsAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<ConsultationNoteRow>> ListAsync(ConsultationQuery q, CancellationToken ct = default);
    /// <summary>Audit trail: a doctor opened a patient record / a consultation document was printed.</summary>
    Task LogAccessAsync(string action, string entityType, string entityId, string description, CancellationToken ct = default);
}

/// <summary>
/// Update 20: consultations recorded by doctors with their own login. Saving never overwrites silently – every save (the original and
/// each correction with its reason) is kept as a revision. A doctor can only record and correct his own consultations; the follow-up date
/// is a recommendation (Reception / Admin book the appointment).
/// </summary>
public sealed class ConsultationService : IConsultationService
{
    private readonly HmsDbContext _db;
    private readonly IPermissionService _permissions;
    private readonly IAuditService _audit;
    private readonly IRequestContext _ctx;
    private readonly HospitalClock _clock;
    private readonly IDiseaseService _diseases;

    public ConsultationService(HmsDbContext db, IPermissionService permissions, IAuditService audit, IRequestContext ctx, HospitalClock clock, IDiseaseService diseases)
    {
        _db = db;
        _permissions = permissions;
        _audit = audit;
        _ctx = ctx;
        _clock = clock;
        _diseases = diseases;
    }

    public async Task<ConsultationAccess> AccessAsync(CancellationToken ct = default)
    {
        if (_ctx.UserId is not int me) return new ConsultationAccess(null, false, false, false);
        var perms = await _permissions.GetEffectivePermissionsAsync(me, ct);
        var doctor = await _db.Doctors.AsNoTracking().FirstOrDefaultAsync(d => d.UserId == me, ct);
        return new ConsultationAccess(doctor, perms.Contains(Perm.DoctorsConsult), perms.Contains(Perm.DoctorsPrintPrescriptions), perms.Contains(Perm.DoctorsViewAllConsultations));
    }

    private static string? Clean(string? v, int max)
    {
        if (string.IsNullOrWhiteSpace(v)) return null;
        var t = v.Trim().Replace("\r\n", "\n");
        return t.Length > max ? t[..max] : t;
    }

    public async Task<ServiceResult<long>> SaveAsync(long? id, ConsultationInput i, string? reason, uint? rowVersion, CancellationToken ct = default)
    {
        var access = await AccessAsync(ct);
        if (!access.CanConsult) return ServiceResult<long>.Fail("You are not allowed to record consultations.");
        if (access.OwnDoctor is not { } me) return ServiceResult<long>.Fail("Only a doctor's own login can record consultations (this account is not linked to a doctor).");
        if (!me.IsActive) return ServiceResult<long>.Fail("This doctor is inactive.");
        var diagnosis = Clean(i.Diagnosis, 1000);
        if (diagnosis is null) return ServiceResult<long>.Fail("Enter the diagnosis.");
        if ((i.Prescription?.Length ?? 0) > 4000 || (i.TreatmentNotes?.Length ?? 0) > 4000) return ServiceResult<long>.Fail("Prescription or treatment notes are too long (max 4000 characters).");
        var today = await _clock.TodayAsync();
        if (i.FollowUpDate is DateOnly f && (f < today || f > today.AddYears(2))) return ServiceResult<long>.Fail("The follow-up date must be from today up to two years ahead.");
        var now = _clock.UtcNow;

        Consultation c;
        if (id is null)
        {
            var patient = await _db.Patients.AsNoTracking().FirstOrDefaultAsync(p => p.Id == i.PatientId, ct);
            if (patient is null) return ServiceResult<long>.Fail("Patient not found.");
            Appointment? appt = null;
            if (i.AppointmentId is long aid)
            {
                appt = await _db.Appointments.FirstOrDefaultAsync(a => a.Id == aid, ct);
                if (appt is null || appt.PatientId != patient.Id) return ServiceResult<long>.Fail("The appointment does not belong to this patient.");
                if (appt.DoctorId != me.Id) return ServiceResult<long>.Fail("This appointment is with another doctor.");
                if (appt.Status == AppointmentStatus.Cancelled) return ServiceResult<long>.Fail("The appointment was cancelled.");
            }
            var encounterId = appt?.EncounterId ?? i.EncounterId;
            if (encounterId is long eid && !await _db.PatientEncounters.AnyAsync(e => e.Id == eid && e.PatientId == patient.Id, ct))
                return ServiceResult<long>.Fail("The visit does not belong to this patient.");
            c = new Consultation
            {
                PatientId = patient.Id, DoctorId = me.Id, AppointmentId = appt?.Id, EncounterId = encounterId, ConsultationDate = today,
                CreatedUtc = now, CreatedByUserId = _ctx.UserId, CreatedByUsername = _ctx.Username, Revision = 1
            };
            _db.Consultations.Add(c);
            if (appt is { Status: AppointmentStatus.Booked }) { appt.Status = AppointmentStatus.Seen; appt.SeenUtc = now; }
        }
        else
        {
            var found = await _db.Consultations.FirstOrDefaultAsync(x => x.Id == id, ct);
            if (found is null) return ServiceResult<long>.Fail("Consultation not found.");
            if (!access.CanEdit(found)) return ServiceResult<long>.Fail("You can only correct your own consultations.");
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 3) return ServiceResult<long>.Fail("Enter the reason for the correction (the earlier version is kept).");
            c = found;
            if (rowVersion is uint rv) _db.Entry(c).Property(x => x.RowVersion).OriginalValue = rv;
            c.Revision++;
        }
        c.Complaint = Clean(i.Complaint, 1000);
        c.Diagnosis = diagnosis;
        c.TreatmentNotes = Clean(i.TreatmentNotes, 4000);
        c.Prescription = Clean(i.Prescription, 4000);
        c.FollowUpDate = i.FollowUpDate;
        c.FollowUpAdvice = Clean(i.FollowUpAdvice, 500);
        c.UpdatedUtc = now;
        c.UpdatedByUsername = _ctx.Username;
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            return ServiceResult<long>.Fail("This consultation was changed on another computer. Please reload and try again.");
        }
        _db.ConsultationRevisions.Add(new ConsultationRevision
        {
            ConsultationId = c.Id, Revision = c.Revision, Complaint = c.Complaint, Diagnosis = c.Diagnosis, TreatmentNotes = c.TreatmentNotes,
            Prescription = c.Prescription, FollowUpDate = c.FollowUpDate, FollowUpAdvice = c.FollowUpAdvice,
            Reason = id is null ? null : Clean(reason, 500), SavedUtc = now, SavedByUserId = _ctx.UserId, SavedByUsername = _ctx.Username
        });
        _audit.Add(id is null ? AuditActions.ConsultationCreated : AuditActions.ConsultationRevised, "Consultation", c.Id.ToString(),
            id is null ? $"Consultation {c.Number} by {me.Name} (patient #{c.PatientId})" : $"Consultation {c.Number} corrected (revision {c.Revision}): {Clean(reason, 200)}",
            newValues: new { c.Diagnosis, c.FollowUpDate, c.Revision });
        await _db.SaveChangesAsync(ct);
        if (id is null && !string.IsNullOrWhiteSpace(i.DiseaseName))
        {
            var perms = await _permissions.GetEffectivePermissionsAsync(_ctx.UserId!.Value, ct);
            await _diseases.RecordAsync(c.PatientId, i.DiseaseName, c.EncounterId, c.AppointmentId, perms.Contains(Perm.DiseasesAdd), ct: ct);
        }
        return ServiceResult<long>.Ok(c.Id);
    }

    public Task<Consultation?> GetAsync(long id, CancellationToken ct = default) =>
        _db.Consultations.AsNoTracking().Include(c => c.Patient).Include(c => c.Doctor).ThenInclude(d => d!.Department).FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<IReadOnlyList<ConsultationRevision>> RevisionsAsync(long id, CancellationToken ct = default) =>
        await _db.ConsultationRevisions.AsNoTracking().Where(r => r.ConsultationId == id).OrderByDescending(r => r.Revision).ToListAsync(ct);

    public async Task<IReadOnlyList<ConsultationNoteRow>> ListAsync(ConsultationQuery q, CancellationToken ct = default)
    {
        var query = _db.Consultations.AsNoTracking().AsQueryable();
        if (q.DoctorId is int d) query = query.Where(c => c.DoctorId == d);
        if (q.PatientId is long p) query = query.Where(c => c.PatientId == p);
        if (q.From is DateOnly from) query = query.Where(c => c.ConsultationDate >= from);
        if (q.To is DateOnly to) query = query.Where(c => c.ConsultationDate <= to);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim().ToUpper();
            query = query.Where(c => c.Patient!.FullName.ToUpper().Contains(s) || c.Patient.PatientNumber.ToUpper().Contains(s) || c.Diagnosis.ToUpper().Contains(s));
        }
        var rows = await query.OrderByDescending(c => c.ConsultationDate).ThenByDescending(c => c.Id).Take(Math.Clamp(q.Take, 1, 1000))
            .Select(c => new { c.Id, c.ConsultationDate, c.DoctorId, Doctor = c.Doctor!.Name, c.PatientId, c.Patient!.PatientNumber, c.Patient.FullName,
                c.Diagnosis, c.Prescription, c.TreatmentNotes, c.FollowUpDate, c.Revision }).ToListAsync(ct);
        return rows.Select(r => new ConsultationNoteRow(r.Id, $"RX-{r.Id:D6}", r.ConsultationDate, r.DoctorId, r.Doctor, r.PatientId, r.PatientNumber, r.FullName,
            r.Diagnosis, r.Prescription, r.TreatmentNotes, r.FollowUpDate, r.Revision)).ToList();
    }

    public Task LogAccessAsync(string action, string entityType, string entityId, string description, CancellationToken ct = default) =>
        _audit.LogAsync(action, entityType, entityId, description, ct: ct);
}
