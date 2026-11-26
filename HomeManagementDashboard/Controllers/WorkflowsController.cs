using HomeManagementDashboard.Models;
using HomeManagementDashboard.Services;
using Microsoft.AspNetCore.Mvc;

namespace HomeManagementDashboard.Controllers;

public record CreateWorkflowRequest(
    string Name,
    string? Description,
    WorkflowTriggerType TriggerType,
    string TriggerDeviceFilter,
    WorkflowMetricField ConditionField,
    ComparisonOperator ConditionOperator,
    string ConditionTargetValue,
    WorkflowActionType ActionType,
    string ActionTargetDevice,
    string ActionCommand,
    string? NotificationMessage = null,
    int CooldownSeconds = 30);

/// <summary>
/// REST Web API controller for creating, managing, and triggering persisted smart home automation workflows.
/// </summary>
[ApiController]
[Route("api/workflows")]
public class WorkflowsController : ControllerBase
{
    private readonly WorkflowEngineService _workflows;

    public WorkflowsController(WorkflowEngineService workflows)
    {
        _workflows = workflows;
    }

    [HttpGet]
    public IActionResult GetAll()
    {
        return Ok(new
        {
            rules = _workflows.GetRules(),
            recentExecutions = _workflows.GetExecutionHistory()
        });
    }

    [HttpPost]
    public IActionResult Create([FromBody] CreateWorkflowRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
            return BadRequest(new { error = "Workflow Name is required." });

        var rule = _workflows.AddRule(new WorkflowRule
        {
            Name = request.Name.Trim(),
            Description = request.Description ?? string.Empty,
            IsEnabled = true,
            TriggerType = request.TriggerType,
            TriggerDeviceFilter = string.IsNullOrWhiteSpace(request.TriggerDeviceFilter) ? "*" : request.TriggerDeviceFilter.Trim(),
            CooldownSeconds = Math.Max(5, request.CooldownSeconds),
            Condition = new WorkflowCondition
            {
                Field = request.ConditionField,
                Operator = request.ConditionOperator,
                TargetValue = request.ConditionTargetValue
            },
            Action = new WorkflowActionDefinition
            {
                ActionType = request.ActionType,
                TargetDeviceNameOrUrl = string.IsNullOrWhiteSpace(request.ActionTargetDevice) ? "Device1" : request.ActionTargetDevice.Trim(),
                CommandOrActionName = string.IsNullOrWhiteSpace(request.ActionCommand) ? "INFO" : request.ActionCommand.Trim(),
                NotificationMessage = request.NotificationMessage
            }
        });

        return Created($"/api/workflows/{rule.Id}", rule);
    }

    [HttpPatch("{id}/toggle")]
    public IActionResult Toggle(string id)
    {
        if (!_workflows.ToggleRule(id))
            return NotFound(new { error = $"Workflow '{id}' was not found." });

        return Ok(new { id, toggled = true });
    }

    [HttpPost("{id}/trigger")]
    public async Task<IActionResult> Trigger(string id)
    {
        var (success, output) = await _workflows.TriggerRuleManuallyAsync(id);
        return Ok(new { id, success, output });
    }

    [HttpDelete("{id}")]
    public IActionResult Delete(string id)
    {
        if (!_workflows.RemoveRule(id))
            return NotFound(new { error = $"Workflow '{id}' was not found." });

        return NoContent();
    }
}
