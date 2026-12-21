using FModel.Api;
using FModel.ViewModels;

namespace FModel.Services;

public static class ApplicationService
{
    public static ThreadWorkerViewModel ThreadWorkerView { get; } = new();
    public static ApplicationViewModel ApplicationView { get; } = new();
    public static ApiClient Api { get; } = new();
}
