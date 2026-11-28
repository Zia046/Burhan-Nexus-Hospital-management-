using System.ComponentModel.DataAnnotations;

namespace BurhanNexus.HMS.Core.Domain;

/// <summary>Update 20: optional profile picture of a doctor (kept apart so doctor lists never load images).</summary>
public class DoctorPhoto
{
    public int DoctorId { get; set; }
    public byte[] Data { get; set; } = Array.Empty<byte>();
    [MaxLength(50)] public string ContentType { get; set; } = "image/png";
    public DateTime UpdatedUtc { get; set; }
}

/// <summary>
/// Update 20: a doctor's consultation – diagnosis, treatment notes, prescription and follow-up recommendation, recorded by the doctor
/// himself (his own login). A saved consultation is never overwritten silently: every save keeps a full <see cref="ConsultationRevision"/>.
/// The follow-up date is only a recommendation – the appointment itself is booked by Reception / Admin.
/// </summary>
public class Consultation
{
    public long Id { get; set; }
    public long PatientId { get; set; }
    public Patient? Patient { get; set; }
    public int DoctorId { get; set; }
    public Doctor? Doctor { get; set; }
    public long? EncounterId { get; set; }
    public long? AppointmentId { get; set; }
    public DateOnly ConsultationDate { get; set; }
    [MaxLength(1000)] public string? Complaint { get; set; }
    [MaxLength(1000)] public string Diagnosis { get; set; } = string.Empty;
    [MaxLength(4000)] public string? TreatmentNotes { get; set; }
    /// <summary>The prescription (one medicine / instruction per line).</summary>
    [MaxLength(4000)] public string? Prescription { get; set; }
    public DateOnly? FollowUpDate { get; set; }
    [MaxLength(500)] public string? FollowUpAdvice { get; set; }
    /// <summary>1 = as first saved; increases with every correction.</summary>
    public int Revision { get; set; } = 1;
    public DateTime CreatedUtc { get; set; }
    public int? CreatedByUserId { get; set; }
    [MaxLength(64)] public string? CreatedByUsername { get; set; }
    public DateTime UpdatedUtc { get; set; }
    [MaxLength(64)] public string? UpdatedByUsername { get; set; }
    public uint RowVersion { get; set; }

    public string Number => $"RX-{Id:D6}";
}

/// <summary>Update 20: a full copy of a consultation as saved (revision 1 = original). Never changed or deleted.</summary>
public class ConsultationRevision
{
    public long Id { get; set; }
    public long ConsultationId { get; set; }
    public int Revision { get; set; }
    [MaxLength(1000)] public string? Complaint { get; set; }
    [MaxLength(1000)] public string Diagnosis { get; set; } = string.Empty;
    [MaxLength(4000)] public string? TreatmentNotes { get; set; }
    [MaxLength(4000)] public string? Prescription { get; set; }
    public DateOnly? FollowUpDate { get; set; }
    [MaxLength(500)] public string? FollowUpAdvice { get; set; }
    [MaxLength(500)] public string? Reason { get; set; }
    public DateTime SavedUtc { get; set; }
    public int? SavedByUserId { get; set; }
    [MaxLength(64)] public string? SavedByUsername { get; set; }
}
