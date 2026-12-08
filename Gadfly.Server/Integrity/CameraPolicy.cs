namespace Gadfly.Server.Integrity;

/// <summary>
/// Whether the exam needs a working camera (GAD-T1046). Off by default, because not every student has one: a camera that is
/// denied, missing, busy or lost then never blocks Begin exam and never pauses the examiner, while the preview and the eye
/// tracking still run when a camera works. <c>Gadfly:Integrity:CameraRequired=true</c> makes it mandatory again (GAD-T239).
/// </summary>
public static class CameraPolicy
{
    public const string RequiredSetting = "Gadfly:Integrity:CameraRequired";

    public static bool Required(IConfiguration config) => config.GetValue(RequiredSetting, false);
}
