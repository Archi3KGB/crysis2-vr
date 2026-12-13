using System.Drawing;

internal static unsafe partial class Program
{
    private static class VrPlayGuide
    {
        private sealed record Tip(string Title, string RussianTitle, string Text, string RussianText);
        private sealed record Topic(string Title, string RussianTitle, params Tip[] Tips);

        private static readonly Rectangle Previous = new(624, 648, 185, 47);
        private static readonly Rectangle Next = new(820, 648, 286, 47);
        private const int PreviousHit = 30, NextHit = 31;

        private static readonly Topic[] Topics =
        {
            new("Getting started", "Первые шаги",
                new("Move and look", "Ходьба и обзор",
                    "Use the left stick to move and the right stick to turn. Look around naturally with your head.",
                    "Левый стик — ходьба, правый — поворот. Для обзора поворачивайте голову."),
                new("Jump and crouch", "Прыжок и присед",
                    "Flick the turn stick up to jump or down to crouch. Physical crouch also works when enabled.",
                    "Толкните стик поворота вверх для прыжка или вниз для приседа. Можно приседать телом."),
                new("Sprint", "Бег",
                    "Sprint while moving — {Sprint}. Lowering a two-handed rifle also starts a sprint.",
                    "Бег на ходу — {Sprint}. Можно также опустить оружие, удерживая его двумя руками."),
                new("Pause and calibrate", "Пауза и калибровка",
                    "Pause — {Pause}. Point with your right hand and squeeze its trigger. Set your height and reach under Fit.",
                    "Пауза — {Pause}. Укажите правой рукой и нажмите курок. Рост и размах рук — в калибровке.")),
            new("Weapons and optics", "Оружие и прицелы",
                new("Hold, aim and fire", "Хват, прицел и огонь",
                    "Squeeze Left Grip near the foregrip. Right Trigger fires. Left Trigger zooms while you hold the foregrip or use the visor.",
                    "Сожмите левый хват рядом с цевьём. Правый курок — огонь. Левый приближает при хвате за цевьё или в визоре."),
                new("Reload and attachments", "Перезарядка и обвесы",
                    "{Reload} · tap to reload, hold for Weapon Setup. Point with the left hand and squeeze Left Trigger, or bring the menu close and tap. Click the right stick to close.",
                    "{Reload} · нажатие — перезарядка, удержание — обвесы. Выберите указателем и левым курком или коснитесь пункта пальцем. Правый стик закрывает меню."),
                new("Cycle weapons and explosives", "Смена оружия и взрывчатки",
                    "{Cycle} · tap for next weapon, hold for explosives. Change firing mode — {FireMode}.",
                    "{Cycle} · нажатие — смена оружия, удержание — взрывчатка. Режим огня — {FireMode}."),
                new("Use a scope", "Оптический прицел",
                    "Hold the foregrip, bring the scope to your eye and squeeze Left Trigger. Move away from the scope to return to the normal view.",
                    "Возьмитесь за цевьё, поднесите прицел к глазу и нажмите левый курок. Отведите оружие, чтобы вернуться к обычному виду.")),
            new("Nanosuit and modules", "Нанокостюм и модули",
                new("Open the suit selector", "Выбор режима костюма",
                    "Touch the left thumb rest, wave your left hand toward a choice, then lift your thumb to confirm.",
                    "Коснитесь площадки слева, взмахните левой рукой к значку и уберите большой палец."),
                new("Choose a mode", "Выбор режима",
                    "Wave left for Armor, down-right for Cloak, or up for Modules. Without a thumb rest, hold the sprint button while stopped ({Sprint}).",
                    "Влево — броня, вниз-вправо — маскировка, вверх — модули. Без сенсора на месте удерживайте кнопку бега ({Sprint})."),
                new("Buy and change modules", "Покупка и смена модулей",
                    "Collect Nano Catalyst. Point with the left hand and squeeze Left Trigger, or tap a module to buy or equip it.",
                    "Собирайте нанокатализатор. Наведите левую руку и нажмите левый курок или коснитесь модуля."),
                new("Close the modules panel", "Выход из меню модулей",
                    "Click the left stick or select Close with the pointer and Right Trigger.",
                    "Нажмите левый стик или выберите «Закрыть» указателем и правым курком.")),
            new("Interactions and grenades", "Действия и гранаты",
                new("Pick up and use", "Подбор и взаимодействие",
                    "Follow the prompt and squeeze Left Grip. Move your hand away from the foregrip to free it for interaction.",
                    "Следуйте подсказке и сожмите левый хват. Отведите руку от цевья перед взаимодействием."),
                new("Grab and throw", "Захват и бросок",
                    "Squeeze Left Grip at a Grab prompt. Release Left Grip to throw the prop or enemy.",
                    "По подсказке «Схватить» сожмите левый хват. Отпустите хват, чтобы бросить предмет или врага."),
                new("Grab and throw a grenade", "Захват и бросок гранаты",
                    "With grenades in stock, squeeze Left Grip at your left hip. Swing your hand and release the grip to throw.",
                    "Если есть гранаты, сожмите левый хват у левого бедра. Взмахните рукой и отпустите хват для броска."),
                new("Visor and Nanovision", "Визор и нановидение",
                    "Visor — {Visor}. Left Trigger zooms and Right Trigger tags. Squeeze Left Grip near your left temple for Nanovision.",
                    "Визор — {Visor}. Левый курок — зум, правый — метка. Для нановидения сожмите хват у левого виска."),
                new("Melee", "Ближний бой",
                    "Swing a free fist to punch. Follow the prompt for kicks, heavy objects and contextual actions.",
                    "Для удара взмахните свободным кулаком. Для пинков и действий с предметами следуйте подсказкам.")),
            new("Vehicles and mounted guns", "Транспорт и турели",
                new("Get in and drive", "Посадка и управление",
                    "Face the vehicle and squeeze Left Grip when prompted. Use the move stick for steering, forward and reverse.",
                    "Посмотрите на машину и сожмите левый хват по подсказке. Стик движения — поворот, газ и задний ход."),
                new("Aim and fire from the driver's seat", "Прицел и огонь с места водителя",
                    "Hold both grips and move your hands to aim an armed vehicle. Right Trigger fires primary, Left Trigger fires secondary.",
                    "Удерживайте оба хвата и двигайте руками. Правый курок — основное оружие, левый — дополнительное."),
                new("Switch seats, pause or exit", "Смена места, пауза и выход",
                    "Tap Y to change seats, hold Y to pause, or press X to exit the vehicle.",
                    "Нажмите Y для смены места, удерживайте Y для паузы. Нажмите X, чтобы выйти из машины."),
                new("Use a mounted gun", "Стационарное оружие",
                    "Use Left Grip when prompted. Hold both grips to aim and use Right Trigger to fire. Follow the prompt to detach.",
                    "Сожмите левый хват по подсказке. Прицеливайтесь двумя хватами, стреляйте правым курком. Снятие — по подсказке."))
        };

        public static int Hit(int page, int x, int y) =>
            page > 0 && Previous.Contains(x, y) ? PreviousHit :
            page + 1 < Topics.Length && Next.Contains(x, y) ? NextHit : 0;

        public static int Select(int page, int hit) => hit switch
        {
            PreviousHit => Math.Max(0, page - 1),
            NextHit => Math.Min(Topics.Length - 1, page + 1),
            _ => page
        };

        public static void Draw(VrMenuSurface surface, int page, VrFitProfile profile, int hover, VrLanguage language)
        {
            var topic = Topics[page];
            bool russian = language == VrLanguage.Russian;
            surface.Text(russian ? topic.RussianTitle : topic.Title, new(300, 86, 798, 51), title: true);
            for (int i = 0; i < topic.Tips.Length; i++)
            {
                var tip = topic.Tips[i];
                int y = 143 + i * 112;
                string explanation = russian ? tip.RussianText : tip.Text;
                if (page == 0 && i == 0 && profile.RightStickMovement)
                    explanation = VrText(language,
                        "Use the right stick to move and the left stick to turn. Look around naturally with your head.",
                        "Правый стик — ходьба, левый — поворот. Для обзора поворачивайте голову.");
                if (page == 2 && i == 0 && profile.SuitUsesRightHand)
                    explanation = VrText(language,
                        "Touch the left thumb rest, wave your right hand toward a choice, then lift your thumb to confirm.",
                        "Коснитесь площадки слева, взмахните правой рукой к значку и уберите большой палец.");
                surface.Text(russian ? tip.RussianTitle : tip.Title, new(301, y, 780, 34));
                surface.Paragraph(ShowBindings(explanation, profile.Controls, russian), new(301, y + 37, 780, 62));
            }
            surface.Text($"{page + 1} / {Topics.Length}", new(432, 648, 175, 47), muted: true, center: true);
            if (page > 0)
                surface.Button(Previous, VrText(language, "Previous", "Назад"), hover == PreviousHit, center: true);
            if (page + 1 < Topics.Length)
                surface.Button(Next, VrText(language, "Next", "Далее"), hover == NextHit, center: true);
        }

        private static string ShowBindings(string text, VrButtonBindings bindings, bool russian)
        {
            if (!text.Contains('{')) return text;
            foreach (VrControl control in VrButtonBindings.Actions)
            {
                VrButton button = bindings.For(control);
                string name = russian ? button switch
                {
                    VrButton.LeftStick => "Левый стик (нажатие)",
                    VrButton.RightStick => "Правый стик (нажатие)",
                    _ => VrButtonBindings.Name(button, russian)
                } : VrButtonBindings.Name(button, russian);
                text = text.Replace($"{{{control}}}", name, StringComparison.Ordinal);
            }
            return text;
        }
    }
}
