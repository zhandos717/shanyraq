using System.IO;
using System.Runtime.CompilerServices;
using Shanyraq.Core;

namespace Shanyraq;

/// <summary>
/// Shanyraq.exe — one program for both roles:
///   Shanyraq.exe            the saved role, or the "who is this computer?" chooser on first run
///   Shanyraq.exe teacher    teacher app (WPF): see <see cref="Teacher.App"/> for its options
///   Shanyraq.exe student    student agent (WinForms tray): see <see cref="Student.StudentApp"/> for its options
/// Older command lines keep working: agent-only flags select the student, --demo / --screenshot the teacher.
/// The student path never touches WPF, so the agent starts fast and stays small.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var config = ShanyraqConfig.Load(Roles.Opt(args, "--config"));
        var role = Roles.Resolve(args, config.Role, config.Teacher is not null, config.Student is not null);
        return role == Roles.Student ? RunStudent(args) : RunTeacher(chooseRole: role is null);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunStudent(string[] args) => Student.StudentApp.Run(args);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunTeacher(bool chooseRole)
    {
        Teacher.App.ChooseRole = chooseRole;
        var app = new Teacher.App();
        app.InitializeComponent();
        return app.Run();
    }
}
