internal static unsafe partial class Program
{
    private enum VrButton { Unbound = -1, A, B, X, Y, LeftStick, RightStick }
    private enum VrControl { Reload, Cycle, Visor, Pause, Sprint, FireMode }

    private readonly record struct VrButtonBindings(VrButton Reload, VrButton Cycle, VrButton Visor,
        VrButton Pause, VrButton Sprint, VrButton FireMode)
    {
        public static readonly VrButtonBindings Default = new(
            VrButton.A, VrButton.B, VrButton.X, VrButton.Y, VrButton.LeftStick, VrButton.RightStick);
        public static readonly VrControl[] Actions = Enum.GetValues<VrControl>();
        public static readonly VrButton[] Choices =
            { VrButton.A, VrButton.B, VrButton.X, VrButton.Y, VrButton.LeftStick, VrButton.RightStick, VrButton.Unbound };

        public VrButton For(VrControl action) => action switch
        {
            VrControl.Reload => Reload,
            VrControl.Cycle => Cycle,
            VrControl.Visor => Visor,
            VrControl.Pause => Pause,
            VrControl.Sprint => Sprint,
            VrControl.FireMode => FireMode,
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

        public bool IsValid()
        {
            int used = 0;
            foreach (VrControl action in Actions)
            {
                int button = (int)For(action);
                if (button == (int)VrButton.Unbound) continue;
                if (button < 0 || button > (int)VrButton.RightStick || (used & (1 << button)) != 0) return false;
                used |= 1 << button;
            }
            return true;
        }

        public VrControl? BindingFor(VrButton button)
        {
            if (button == VrButton.Unbound) return null;
            foreach (VrControl action in Actions)
                if (For(action) == button) return action;
            return null;
        }

        public VrButtonBindings Assign(VrControl action, VrButton button)
        {
            var updated = BindingFor(button) is VrControl previous && previous != action
                ? Set(previous, VrButton.Unbound) : this;
            return updated.Set(action, button);
        }

        private VrButtonBindings Set(VrControl action, VrButton button) => action switch
        {
            VrControl.Reload => this with { Reload = button },
            VrControl.Cycle => this with { Cycle = button },
            VrControl.Visor => this with { Visor = button },
            VrControl.Pause => this with { Pause = button },
            VrControl.Sprint => this with { Sprint = button },
            VrControl.FireMode => this with { FireMode = button },
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };

        public static string Name(VrButton button, bool russian) => button switch
        {
            VrButton.Unbound => russian ? "Без кнопки" : "Unbound",
            VrButton.LeftStick => russian ? "Нажать левый стик" : "Left stick click",
            VrButton.RightStick => russian ? "Нажать правый стик" : "Right stick click",
            _ => button.ToString()
        };

        public static string ActionName(VrControl action, bool russian) => action switch
        {
            VrControl.Reload => russian ? "Перезарядка" : "Reload",
            VrControl.Cycle => russian ? "Смена оружия" : "Weapon cycle",
            VrControl.Visor => russian ? "Визор" : "Visor",
            VrControl.Pause => russian ? "Пауза" : "Pause",
            VrControl.Sprint => russian ? "Бег" : "Sprint",
            VrControl.FireMode => russian ? "Режим огня" : "Fire mode",
            _ => throw new ArgumentOutOfRangeException(nameof(action))
        };
    }
}
