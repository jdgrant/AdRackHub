using AdRackHub.Models;
using AdRackHub.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace AdRackHub.Controllers;

[Authorize(Roles = $"{AppRoles.Customers},{AppRoles.RoutesStops},{AppRoles.Admin}")]
public class DriverNotesController : Controller
{
    private readonly DriverNotesIssueService _notes;

    public DriverNotesController(DriverNotesIssueService notes)
    {
        _notes = notes;
    }

    public async Task<IActionResult> Index(CancellationToken cancellationToken)
    {
        var draft = await _notes.DraftAsync(cancellationToken);
        return View(draft);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Publish(string[]? shown, string[]? include, CancellationToken cancellationToken)
    {
        var id = await _notes.PublishAsync(shown ?? Array.Empty<string>(), include ?? Array.Empty<string>(), User.Identity?.Name, cancellationToken);
        if (id == 0)
        {
            TempData["Error"] = "There are no new changes to publish.";
            return RedirectToAction(nameof(Index));
        }

        return RedirectToAction(nameof(Issue), new { id });
    }

    public async Task<IActionResult> Issue(int id, CancellationToken cancellationToken)
    {
        var document = await _notes.GetAsync(id, cancellationToken);
        if (document == null)
            return NotFound();
        return View(document);
    }

    public async Task<IActionResult> Pdf(int id, CancellationToken cancellationToken)
    {
        var pdf = await _notes.PdfAsync(id, cancellationToken);
        if (pdf == null)
            return NotFound();
        return File(pdf, "application/pdf", $"Driver-notes-{id}.pdf");
    }
}
