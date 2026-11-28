using BurhanNexus.HMS.Core.Abstractions;
using BurhanNexus.HMS.Core.Domain;
using BurhanNexus.HMS.Core.Security;
using BurhanNexus.HMS.Infrastructure.Patients;
using BurhanNexus.HMS.Web.Security;
using Microsoft.AspNetCore.Mvc;

namespace BurhanNexus.HMS.Web.Pages.Doctors;

/// <summary>
/// Update 20: the doctor records a consultation – diagnosis, treatment notes, prescription and follow-up recommendation – with the
/// patient's history beside it. A correction needs a reason and keeps the earlier version (revision history).
/// </summary>
[HasPermission(Perm.DoctorsConsult)]
public class ConsultModel : HmsPageModel
{
    private readonly IConsultationService _consultations;
    private readonly IPatientService _patients;
    private readonly HospitalClock _clock;

    public ConsultModel(IConsultationService consultations, IPatientService patients, HospitalClock clock)
    {
        _consultations = consultations;
        _patients = patients;
        _clock = clock;
    }

    [BindProperty(SupportsGet = true)] public long? Id { get; set; }
    [BindProperty(SupportsGet = true)] public long PatientId { get; set; }
    [BindProperty(SupportsGet = true)] public long? AppointmentId { get; set; }
    [BindProperty] public ConsultationInput Form { get; set; } = new();
    [BindProperty] public string? Reason { get; set; }
    [BindProperty] public uint? RowVersion { get; set; }

    public Patient Patient { get; private set; } = null!;
    public Doctor? Me { get; private set; }
    public Consultation? Editing { get; private set; }
    public string AgeText { get; private set; } = "—";
    public DateOnly Today { get; private set; }
    public IReadOnlyList<ConsultationNoteRow> History { get; private set; } = Array.Empty<ConsultationNoteRow>();

    private async Task<IActionResult?> LoadAsync()
    {
        ViewData["Nav"] = "doctor-workspace";
        var access = await _consultations.AccessAsync();
        Me = access.OwnDoctor;
        Today = await _clock.TodayAsync();
        if (Id is long id)
        {
            Editing = await _consultations.GetAsync(id);
            if (Editing is null) return NotFound();
            if (!access.CanEdit(Editing)) return Forbid();
            PatientId = Editing.PatientId;
        }
        var p = await _patients.GetAsync(PatientId);
        if (p is null) return NotFound();
        Patient = p;
        AgeText = AgeCalculator.Of(p, Today)?.ToString() ?? "—";
        History = (await _consultations.ListAsync(new ConsultationQuery { PatientId = p.Id, Take = 20 })).Where(c => c.Id != Id).ToList();
        return null;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (await LoadAsync() is { } r) return r;
        if (Editing is { } c)
        {
            Form = new ConsultationInput { PatientId = c.PatientId, Complaint = c.Complaint, Diagnosis = c.Diagnosis, TreatmentNotes = c.TreatmentNotes,
                Prescription = c.Prescription, FollowUpDate = c.FollowUpDate, FollowUpAdvice = c.FollowUpAdvice };
            RowVersion = c.RowVersion;
        }
        await _consultations.LogAccessAsync(AuditActions.PatientRecordViewed, "Patient", PatientId.ToString(), $"Consultation form opened for patient {Patient.PatientNumber}");
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (await LoadAsync() is { } r) return r;
        Form.PatientId = PatientId;
        Form.AppointmentId = Id is null ? AppointmentId : null;
        var saved = await _consultations.SaveAsync(Id, Form, Reason, RowVersion);
        if (!saved.Succeeded) { AddErrors(saved); return Page(); }
        FlashSuccess = Id is null ? "Consultation saved." : "Correction saved – the earlier version is kept in the history.";
        return Redirect($"/Doctors/Consultation/{saved.Value}");
    }
}
