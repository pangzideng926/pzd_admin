using Admin.Framework.Auth;
using Admin.Framework.Logging;
using Admin.Framework.Web;
using Microsoft.AspNetCore.Mvc;

namespace Admin.Server.Features.System.Tasks;

[ApiController]
[Route("api/v1/tasks")]
public sealed class TasksController(
    ITaskService taskService,
    TaskTimeoutScanService timeoutScanService) : ControllerBase
{
    [HttpGet("my-count")]
    public async Task<ApiResult<TaskCountDto>> GetMyCount(CancellationToken ct)
        => ApiResult.Ok(await taskService.GetMyCountAsync(ct));

    [HttpGet]
    [Permission("system:task:select")]
    public async Task<ApiResult<PagedResult<TaskDto>>> GetPage([FromQuery] TaskPageQuery query, CancellationToken ct)
        => ApiResult.Ok(await taskService.GetPageAsync(query, ct));

    [HttpGet("{id:long}")]
    [Permission("system:task:select")]
    public async Task<ApiResult<TaskDetailDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await taskService.GetByIdAsync(id, ct));

    [HttpPost]
    [Permission("system:task:create")]
    [OpLog("创建任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Create([FromBody] TaskCreateRequest request, CancellationToken ct)
        => ApiResult.Ok(await taskService.CreateAsync(request, ct));

    [HttpPost("{id:long}/claim")]
    [Permission("system:task:update")]
    [OpLog("认领任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Claim(long id, [FromBody] TaskNoteRequest? request, CancellationToken ct)
        => ApiResult.Ok(await taskService.ClaimAsync(id, request, ct));

    [HttpPost("{id:long}/start")]
    [Permission("system:task:update")]
    [OpLog("开始处理任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Start(long id, [FromBody] TaskNoteRequest? request, CancellationToken ct)
        => ApiResult.Ok(await taskService.StartAsync(id, request, ct));

    [HttpPost("{id:long}/complete")]
    [Permission("system:task:update")]
    [OpLog("完成任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Complete(long id, [FromBody] TaskNoteRequest? request, CancellationToken ct)
        => ApiResult.Ok(await taskService.CompleteAsync(id, request, ct));

    [HttpPost("{id:long}/confirm")]
    [Permission("system:task:update")]
    [OpLog("确认关闭任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Confirm(long id, [FromBody] TaskNoteRequest? request, CancellationToken ct)
        => ApiResult.Ok(await taskService.ReporterConfirmAsync(id, request, ct));

    [HttpPost("{id:long}/reject")]
    [Permission("system:task:update")]
    [OpLog("退回任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Reject(long id, [FromBody] TaskRejectRequest request, CancellationToken ct)
        => ApiResult.Ok(await taskService.ReporterRejectAsync(id, request, ct));

    [HttpPost("{id:long}/assign")]
    [Permission("system:task:update")]
    [OpLog("指派任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Assign(long id, [FromBody] TaskAssignRequest request, CancellationToken ct)
        => ApiResult.Ok(await taskService.AssignAsync(id, request, ct));

    [HttpPost("{id:long}/cancel")]
    [Permission("system:task:delete")]
    [OpLog("取消任务", "任务中心")]
    public async Task<ApiResult<TaskDto>> Cancel(long id, [FromBody] TaskNoteRequest? request, CancellationToken ct)
        => ApiResult.Ok(await taskService.CancelAsync(id, request, ct));

    [HttpPost("scan-timeouts")]
    [Permission("system:task:other")]
    [OpLog("扫描超时任务", "任务中心")]
    public async Task<ApiResult<TaskTimeoutScanResult>> ScanTimeouts(CancellationToken ct)
        => ApiResult.Ok(await timeoutScanService.ScanCurrentTenantAsync(ct: ct));
}

[ApiController]
[Route("api/v1/task-groups")]
public sealed class TaskGroupsController(ITaskService taskService) : ControllerBase
{
    [HttpGet]
    [Permission("system:task:select")]
    public async Task<ApiResult<PagedResult<TaskGroupDto>>> GetPage([FromQuery] TaskGroupQuery query, CancellationToken ct)
        => ApiResult.Ok(await taskService.GetGroupsPageAsync(query, ct));

    [HttpGet("all")]
    [Permission("system:task:select")]
    public async Task<ApiResult<List<TaskGroupDto>>> GetAll(CancellationToken ct)
        => ApiResult.Ok(await taskService.GetAllGroupsAsync(ct));

    [HttpGet("{id:long}")]
    [Permission("system:task:select")]
    public async Task<ApiResult<TaskGroupDetailDto>> GetById(long id, CancellationToken ct)
        => ApiResult.Ok(await taskService.GetGroupByIdAsync(id, ct));

    [HttpPost]
    [Permission("system:task:create")]
    [OpLog("新增任务处理组", "任务中心")]
    public async Task<ApiResult<TaskGroupDetailDto>> Create([FromBody] TaskGroupSaveRequest request, CancellationToken ct)
        => ApiResult.Ok(await taskService.CreateGroupAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("system:task:update")]
    [OpLog("修改任务处理组", "任务中心")]
    public async Task<ApiResult<TaskGroupDetailDto>> Update(
        long id,
        [FromBody] TaskGroupSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await taskService.UpdateGroupAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("system:task:delete")]
    [OpLog("删除任务处理组", "任务中心")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await taskService.DeleteGroupAsync(id, ct);
        return ApiResult.Ok();
    }

    [HttpPut("{id:long}/members")]
    [Permission("system:task:update")]
    [OpLog("维护处理组成员", "任务中心")]
    public async Task<ApiResult<TaskGroupDetailDto>> SetMembers(
        long id,
        [FromBody] TaskGroupMembersSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await taskService.SetGroupMembersAsync(id, request, ct));
}

[ApiController]
[Route("api/v1/task-escalations")]
public sealed class TaskEscalationsController(ITaskService taskService) : ControllerBase
{
    [HttpGet]
    [Permission("system:task:select")]
    public async Task<ApiResult<PagedResult<TaskEscalationDto>>> GetPage(
        [FromQuery] TaskEscalationQuery query,
        CancellationToken ct)
        => ApiResult.Ok(await taskService.GetEscalationsPageAsync(query, ct));

    [HttpPost]
    [Permission("system:task:create")]
    [OpLog("新增任务升级规则", "任务中心")]
    public async Task<ApiResult<TaskEscalationDto>> Create(
        [FromBody] TaskEscalationSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await taskService.CreateEscalationAsync(request, ct));

    [HttpPut("{id:long}")]
    [Permission("system:task:update")]
    [OpLog("修改任务升级规则", "任务中心")]
    public async Task<ApiResult<TaskEscalationDto>> Update(
        long id,
        [FromBody] TaskEscalationSaveRequest request,
        CancellationToken ct)
        => ApiResult.Ok(await taskService.UpdateEscalationAsync(id, request, ct));

    [HttpDelete("{id:long}")]
    [Permission("system:task:delete")]
    [OpLog("删除任务升级规则", "任务中心")]
    public async Task<ApiResult> Delete(long id, CancellationToken ct)
    {
        await taskService.DeleteEscalationAsync(id, ct);
        return ApiResult.Ok();
    }
}
