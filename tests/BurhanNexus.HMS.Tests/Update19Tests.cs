using System.Net;
using BurhanNexus.HMS.Core.Domain;
using Microsoft.EntityFrameworkCore;
using static BurhanNexus.HMS.Tests.F;

namespace BurhanNexus.HMS.Tests;

/// <summary>Update 19 – Services list (active hospital services only), laboratory separated, doctor account = consultation fees only.</summary>
public partial class FinanceTests
{
    private static string RowOf(string html, string marker)
    {
        var i = html.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(i >= 0, "Row not found: " + marker);
        var end = html.IndexOf("</tr>", i, StringComparison.Ordinal);
        return html[i..end];
    }

    [Fact]
    public async Task Update19_services_list_shows_active_hospital_services_only_and_refuses_laboratory()
    {
        await SetupAsync("Private");
        var admin = await LoginAdminAsync();
        var counter = await CounterAsync(admin, "OPD", "OPD Counter");
        var dressing = await ServiceAsync(admin, "SVC-DRESS19", "Dressing U19", 300);
        var old = await ServiceAsync(admin, "SVC-OLD19", "Retired service U19", 200);
        var lab = await ServiceAsync(admin, "LAB-U19", "Lab test U19", 700, "Laboratory");
        int? catalogueTest;
        await using (var db = Factory.NewDb())
        {
            var s = await db.ServiceItems.SingleAsync(x => x.Id == old);
            s.IsActive = false;
            await db.SaveChangesAsync();
            catalogueTest = await db.LabTests.Where(t => t.ServiceItem!.IsActive).Select(t => (int?)t.ServiceItemId).FirstOrDefaultAsync();
        }
        var pid = await RegisterPatientAsync(admin, PatientFields("Services Only Patient", "Services Father"));

        var html = await admin.GetHtmlAsync($"/Finance/Collect?patientId={pid}");
        Assert.Contains("data-test=\"services-hospital-only\"", html);
        Assert.Contains($"<option value=\"{dressing}\" data-fee", html);
        Assert.DoesNotContain($"<option value=\"{old}\" data-fee", html);
        Assert.DoesNotContain($"<option value=\"{lab}\" data-fee", html);
        if (catalogueTest is int t) Assert.DoesNotContain($"<option value=\"{t}\" data-fee", html);

        // A laboratory investigation cannot be booked or paid through the Services section.
        var refused = await PostCollectAsync(admin, pid, counter, new[] { new Line(lab) });
        Assert.NotEqual(HttpStatusCode.Redirect, refused.StatusCode);
        Assert.Contains("laboratory investigation", Errors(await refused.Content.ReadAsStringAsync()));
        // An inactive service is refused as well.
        Assert.Contains("not available", Errors(await (await PostCollectAsync(admin, pid, counter, new[] { new Line(old) })).Content.ReadAsStringAsync()));
        await using (var db = Factory.NewDb())
            Assert.False(await db.Charges.AnyAsync(c => c.ServiceItemId == lab || c.ServiceItemId == old));
    }

    [Fact]
    public async Task Update19_service_fees_go_to_hospital_and_only_consultation_fees_to_the_doctor()
    {
        await SetupAsync("Private");
        var admin = await LoginAdminAsync();
        var counter = await CounterAsync(admin, "OPD", "OPD Counter");
        var doc = await DoctorAsync(admin, "Dr. Consult Only", "FullFeeToDoctor", 0, 500);
        var service = await ServiceAsync(admin, "SVC-ECGX19", "Hospital service U19", 300);
        var pid = await RegisterPatientAsync(admin, PatientFields("Split Patient", "Split Father"));
        int consult;
        await using (var db = Factory.NewDb()) consult = await db.ServiceItems.Where(s => s.DoctorId == doc && s.Kind == ServiceKind.Consultation).Select(s => s.Id).SingleAsync();

        // The doctor is named on the hospital service too – it still must not reach the doctor's account.
        var receiptId = await CollectAsync(admin, pid, counter, new Line(consult), new Line(service, DoctorId: doc));
        var receipt = await ReceiptAsync(receiptId);
        Assert.Equal(800m, receipt.AmountPaid);
        Assert.Equal(500m, await DoctorPayableAsync(doc));
        await using (var db = Factory.NewDb())
        {
            var svcCharge = await db.Charges.SingleAsync(c => c.ServiceItemId == service);
            Assert.Equal((0m, DoctorShareType.HospitalKeepsAll), (svcCharge.DoctorShareAmount, svcCharge.DoctorShareType));
            var entries = await db.DoctorLedger.Where(e => e.DoctorId == doc).ToListAsync();
            Assert.Single(entries);
            Assert.Equal((500m, 500m), (entries[0].Amount, entries[0].GrossAmount));
        }
        var account = await admin.GetHtmlAsync($"/Finance/Doctors/Account/{doc}");
        Assert.Contains($"data-kpi=\"collected\">Rs. {Money(500)}", account);

        // Revenue report: doctor 500, Hospital Account (services) 300 – each collected rupee counted once.
        var revenue = await admin.GetHtmlAsync("/Finance/Revenue");
        Assert.Contains($"Rs. {Money(500)}", RowOf(revenue, "data-account=\"doctor\""));
        Assert.Contains($"Rs. {Money(300)}", RowOf(revenue, "data-account=\"hospital\""));
        Assert.Contains($"Rs. {Money(0)}", RowOf(revenue, "data-account=\"hospital-consult\""));
    }
}
