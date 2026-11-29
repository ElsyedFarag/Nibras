using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Nibras.Api.Infrastructure;
using Nibras.Application.Admin;

namespace Nibras.Api.Controllers;

/// <summary>تقارير الإدارة (FR-ADM-06) مع تصدير CSV (FR-ADM-05). للمالية والمدير مع MFA.</summary>
[ApiController]
[Route("api/v1/admin/reports")]
[Authorize(Policy = Policies.FinanceStaff)]
public sealed class ReportsController(ISender mediator) : ControllerBase
{
    /// <summary>عمولة المنصة حسب اليوم/المدرس/المادة/المدينة/النمط. الأرقام من دفتر الأستاذ. format=csv للتصدير.</summary>
    [HttpGet("commission")]
    public async Task<IActionResult> Commission(
        [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] ReportGroupBy groupBy = ReportGroupBy.Day,
        [FromQuery] string? format = null, CancellationToken ct = default)
    {
        var report = await mediator.Send(new GetCommissionReportQuery(from, to, groupBy), ct);
        if (string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase))
            return File(CsvWriter.ForCommissionReport(report), "text/csv; charset=utf-8", $"commission-{groupBy.ToString().ToLowerInvariant()}.csv");
        return Ok(report);
    }

    /// <summary>تصدير CSV للحجوزات أو المدفوعات (FR-ADM-05). بلا بيانات شخصية؛ ترويسة X-Truncated عند بلوغ الحد.</summary>
    [HttpGet("export/{kind}")]
    public async Task<IActionResult> Export(string kind, [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, CancellationToken ct)
    {
        if (!Enum.TryParse<ExportKind>(kind, ignoreCase: true, out var k) || !Enum.IsDefined(k))
            throw Nibras.Application.Common.AppException.NotFound();
        var export = await mediator.Send(new ExportCsvQuery(k, from, to), ct);
        Response.Headers["X-Truncated"] = export.Truncated ? "true" : "false";
        Response.Headers["X-Row-Count"] = export.Rows.ToString();
        return File(export.Content, "text/csv; charset=utf-8", export.FileName);
    }
}
