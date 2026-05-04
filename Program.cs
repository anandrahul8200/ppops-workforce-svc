using System.Text.Json;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();

// --- HTTP Client: Auth Service ---
builder.Services.AddHttpClient<AuthServiceClient>(client =>
{
    var baseUrl = Environment.GetEnvironmentVariable("AUTH_SVC_URL") ?? "http://ppops-auth-svc:8080";
    client.BaseAddress = new Uri(baseUrl);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
    client.Timeout = TimeSpan.FromSeconds(10);
});

// --- HTTP Client: Scheduling Service ---
builder.Services.AddHttpClient<SchedulingServiceClient>(client =>
{
    var baseUrl = Environment.GetEnvironmentVariable("SCHEDULING_SVC_URL") ?? "http://ppops-scheduling-svc:8080";
    client.BaseAddress = new Uri(baseUrl);
    client.DefaultRequestHeaders.Add("Accept", "application/json");
    client.Timeout = TimeSpan.FromSeconds(10);
});

var app = builder.Build();

app.MapControllers();
app.Run();

// --- HTTP Client Classes ---
public class AuthServiceClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<AuthServiceClient> _logger;

    public AuthServiceClient(HttpClient httpClient, ILogger<AuthServiceClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<bool> ValidateTokenAsync(string token)
    {
        try
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/validate");
            request.Headers.Add("Authorization", $"Bearer {token}");
            var response = await _httpClient.SendAsync(request);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to validate token with auth-svc");
            return false;
        }
    }
}

public class SchedulingServiceClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<SchedulingServiceClient> _logger;

    public SchedulingServiceClient(HttpClient httpClient, ILogger<SchedulingServiceClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<JsonDocument?> GetMaintenanceWindowAsync(string plantId)
    {
        try
        {
            var response = await _httpClient.GetAsync($"/api/scheduling/maintenance-window?plantId={plantId}");
            response.EnsureSuccessStatusCode();
            var content = await response.Content.ReadAsStringAsync();
            return JsonDocument.Parse(content);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to get maintenance window from scheduling-svc");
            return null;
        }
    }
}

// --- Models ---
public record Worker(string WorkerId, string Name, string Role, string Certification, bool IsAvailable, string AssignedPlant);
public record AssignmentRequest(string WorkerId, string PlantId, string TaskType, string Description, DateTime ScheduledStart, int DurationHours);
public record Assignment(string AssignmentId, string WorkerId, string PlantId, string TaskType, string Status, DateTime ScheduledStart, DateTime ScheduledEnd);

// --- Controller ---
[ApiController]
[Route("api/workforce")]
public class WorkforceController : ControllerBase
{
    private static readonly List<Worker> _workers = new()
    {
        new("W-001", "John Martinez", "Senior Technician", "Turbine Specialist", true, "PLANT-A"),
        new("W-002", "Sarah Chen", "Electrical Engineer", "HV Certified", true, "PLANT-A"),
        new("W-003", "Mike Johnson", "Mechanical Engineer", "Boiler Specialist", false, "PLANT-B"),
        new("W-004", "Lisa Park", "Safety Inspector", "OSHA Certified", true, "PLANT-B"),
        new("W-005", "David Brown", "Control Systems Tech", "DCS Certified", true, "PLANT-A")
    };

    private static readonly List<Assignment> _assignments = new();
    private readonly AuthServiceClient _authClient;
    private readonly SchedulingServiceClient _schedulingClient;
    private readonly ILogger<WorkforceController> _logger;

    public WorkforceController(AuthServiceClient authClient, SchedulingServiceClient schedulingClient, ILogger<WorkforceController> logger)
    {
        _authClient = authClient;
        _schedulingClient = schedulingClient;
        _logger = logger;
    }

    [HttpGet("available")]
    public IActionResult GetAvailableWorkers([FromQuery] string? role = null, [FromQuery] string? plant = null)
    {
        var query = _workers.Where(w => w.IsAvailable);

        if (!string.IsNullOrEmpty(role))
            query = query.Where(w => w.Role.Contains(role, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrEmpty(plant))
            query = query.Where(w => w.AssignedPlant == plant);

        var results = query.ToList();
        return Ok(new { count = results.Count, workers = results });
    }

    [HttpPost("assign")]
    public async Task<IActionResult> AssignWorker([FromBody] AssignmentRequest request)
    {
        var token = HttpContext.Request.Headers["Authorization"].FirstOrDefault()?.Replace("Bearer ", "");
        if (!string.IsNullOrEmpty(token))
        {
            var isValid = await _authClient.ValidateTokenAsync(token);
            if (!isValid)
                return Unauthorized(new { error = "Invalid authentication token" });
        }

        var worker = _workers.FirstOrDefault(w => w.WorkerId == request.WorkerId);
        if (worker == null)
            return NotFound(new { error = $"Worker {request.WorkerId} not found" });
        if (!worker.IsAvailable)
            return Conflict(new { error = $"Worker {request.WorkerId} is not available" });

        var maintenanceWindow = await _schedulingClient.GetMaintenanceWindowAsync(request.PlantId);

        var assignment = new Assignment(
            AssignmentId: $"ASGN-{DateTime.UtcNow:yyyyMMdd}-{Random.Shared.Next(1000, 9999)}",
            WorkerId: request.WorkerId,
            PlantId: request.PlantId,
            TaskType: request.TaskType,
            Status: "scheduled",
            ScheduledStart: request.ScheduledStart,
            ScheduledEnd: request.ScheduledStart.AddHours(request.DurationHours)
        );

        _assignments.Add(assignment);
        _logger.LogInformation("Worker {WorkerId} assigned to {PlantId} for {TaskType}", request.WorkerId, request.PlantId, request.TaskType);
        return Ok(assignment);
    }
}