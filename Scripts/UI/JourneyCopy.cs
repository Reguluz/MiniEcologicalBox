using System.Collections.Generic;

namespace InModifiedYear.UI;

// Key by the original resource text. Custom scenarios can supply their own
// wording without changing IDs, saved progress or the simulation resources.
internal static class JourneyCopy
{
    internal static string Get(string zh, bool english) =>
        Lines.TryGetValue(zh, out var line) ? (english ? line.English : line.ShortChinese ?? zh) : zh;

    private static readonly Dictionary<string, (string? ShortChinese, string English)> Lines = new()
    {
        // Chapters and stage titles
        ["初到山谷"] = (null, "Into the Valley"),
        ["雨落山间"] = (null, "Mountain Rain"),
        ["风与海流"] = (null, "Wind and Currents"),
        ["谷地生灵"] = (null, "Valley Wildlife"),
        ["山海之间"] = (null, "From Peak to Sea"),

        ["敲碎山岩"] = (null, "Break the Rock"),
        ["让山脊升起"] = ("抬高山脊", "Raise a Ridge"),
        ["让浅滩露出水面"] = ("浅滩造岛", "Build an Island"),
        ["给干谷送一场雨"] = ("为干谷引雨", "Bring the Rain"),
        ["让北谷飘雪"] = (null, "Make It Snow"),
        ["把雨留在坡上"] = ("梯田留水", "Catch the Rain"),
        ["引暖风入谷"] = (null, "Bring Warm Winds"),
        ["引暖流入湾"] = (null, "Warm the Bay"),
        ["给海湾降温"] = (null, "Cool the Bay"),
        ["唤醒草甸"] = (null, "Grow a Meadow"),
        ["为梅花鹿找草场"] = ("为鹿育草", "Grass for Deer"),
        ["让雨后的山谷放晴"] = ("雨后放晴", "Clear the Sky"),
        ["在雪地里融出泉眼"] = ("温泉融雪", "Melt the Snow"),
        ["让海水重回浅滩"] = ("开堤引海水", "Let the Sea In"),
        ["给鹿留一片草岸"] = ("为鹿留草岸", "Save the Meadow"),

        // Purpose
        ["让山腰的岩石碎成一层松土。"] = (null, "Turn rock on the hillside into loose soil."),
        ["抬高谷底，在暖谷里造一座凉快的山。"] = ("抬高谷底，看看山顶能凉快多少。", "Raise the valley floor to make a cooler peak."),
        ["在水底垫一座小岛，松手看水退到哪里。"] = ("垫高浅滩，看看水往哪里退。", "Raise the seabed and watch the water recede."),
        ["把雨带引进谷底，让干土喝到水。"] = (null, "Bring rain to the dry valley floor."),
        ["把雨带引向更冷的北方山谷，给地面铺上雪。"] = ("把雨带引向北谷，给地面铺上雪。", "Bring a rain front north to cover the valley in snow."),
        ["修一片梯田，让坡上的土比北边的邻坡更湿。"] = ("修出梯田，和北边的邻坡比土湿。", "Compare soil moisture on the terraces and the slope to the north."),
        ["让风从南边吹进谷地，把暖空气带到山间。"] = ("让南风把暖空气带进山谷。", "Bring warm air into the valley from the south."),
        ["从外海引入暖流，给湾口的空气升温。"] = ("引入暖流，让湾口的空气升温。", "Guide a warm current in from the open sea."),
        ["沿着相同的水道引入寒流，让湾口凉下来。"] = ("沿原水道引入寒流，让湾口降温。", "Send a cold current down the same channel."),
        ["润湿干谷，让野花和草在谷底长起来。"] = ("润湿谷底，让野花和草长起来。", "Water the valley floor to grow grass and wildflowers."),
        ["让谷底长出连片的草，给梅花鹿留一片缓坡。"] = ("让缓坡长满草，给梅花鹿留出草场。", "Grow a patch of grass for sika deer on a gentle slope."),
        ["先让雨水浸润谷底，再驱散雨云，把水分留在土里。"] = ("让雨水浸润谷底，再驱散雨云。", "Soak the valley floor, then clear the clouds."),
        ["等山谷积起薄雪，再用地热融出一小块暖地。"] = ("等积起薄雪，再用温泉融开一小片。", "Let snow settle, then melt a patch with a hot spring."),
        ["先垫出一道小堤，等堤顶露出水面，再挖开缺口让海水回来。"] = ("等堤顶露出水面，再挖开缺口引水。", "Raise a dike above the water, then cut a gap to let the sea back in."),
        ["让谷底长成鹿的栖息地，再挖一条窄沟，尽量保住两侧的草岸。"] = ("先育草，再挖窄沟，保住两岸的草甸。", "Grow a meadow, then dig a narrow channel with grass on both banks."),

        // Step selectors
        ["碎岩"] = (null, "Break rock"),
        ["抬山"] = (null, "Lift ground"),
        ["筑堤"] = (null, "Build dike"),
        ["引雨"] = (null, "Bring rain"),
        ["降雪"] = (null, "Make snow"),
        ["修梯田"] = (null, "Terrace"),
        ["引风"] = (null, "Guide wind"),
        ["引暖流"] = (null, "Warm current"),
        ["引寒流"] = (null, "Cold current"),
        ["育草"] = (null, "Grow grass"),
        ["放晴"] = (null, "Clear sky"),
        ["积雪"] = (null, "Build up snow"),
        ["融雪"] = (null, "Melt snow"),
        ["开缺口"] = (null, "Cut a gap"),
        ["挖窄沟"] = (null, "Dig a channel"),

        // Gestures. The HUD adds key bindings and the suggested duration.
        ["在绿圈中心单击左键"] = ("左键单击绿圈中心", "Left-click the center of the green circle."),
        ["在圈心按住左键"] = ("在绿圈中心按住左键", "Left-click and hold in the green circle."),
        ["按住左键，从圈心拖到箭头末端"] = ("按住左键，从绿圈中心拖到箭头末端", "Hold the left mouse button and drag from the circle to the arrow tip."),
        ["按住左键，从水中绿圈拖向湾内"] = (null, "Hold the left mouse button and drag from the circle into the bay."),
        ["用左键从水中绿圈拖向湾内"] = ("按住左键，从水中绿圈拖向湾内", "Hold the left mouse button and drag from the circle into the bay."),
        ["在同一处按住左键"] = (null, "Hold the left button in the same spot."),
        ["在积雪中心按住左键"] = (null, "Hold the left button in the middle of the snow."),
        ["对准堤顶按住左键"] = (null, "Left-click and hold on the dike crest."),
        ["按住左键，从圈心沿箭头慢慢拖动"] = ("按住左键，从绿圈中心沿箭头慢慢拖动", "Hold the left mouse button and follow the arrow from the green circle."),

        // What changed
        ["地震把岩石震碎，碎屑就地堆成松土。土层厚了，山却未必变高。"] =
            ("震碎的岩石就地变成松土。土层厚了，山却未必变高。", "The quake breaks rock into loose soil. The soil layer can thicken without raising the hill."),
        ["在这座沙盘里，地面每升高 1 米，气温就会下调约 0.65 °C。风和雨也会改变气温。"] =
            ("沙盘里，地面每升高 1 米，气温约降 0.65 °C。风雨也会影响气温。", "Here, each meter of elevation cools the air by about 0.65 °C. Wind and rain also affect temperature."),
        ["泥土把水底垫高，水才往低处流。等几秒钟，岛顶会慢慢露出来。"] =
            ("泥土垫高水底，水往低处流。稍等片刻，岛顶就会露出来。", "As the seabed rises, water drains away. Give the island a moment to emerge."),
        ["空气抬升，水汽凝成雨。雨先落到地面，再渗进土里，所以雨强先变，土湿随后才上升。"] =
            ("空气抬升，水汽凝成雨。雨水要渗进土里，土湿才会上升。", "Moisture in rising air condenses into rain. Soil moisture rises once the rain soaks in."),
        ["山谷移到了北纬 62°。沙盘里气温不高于 1.5 °C 时，降水变成雪。雪强按融化后的水量计算。"] =
            ("北纬 62° 的山谷更冷，沙盘里气温不高于 1.5 °C 时就会下雪。雪强按融水量计算。", "At 62° N, the valley is colder. Here, rain turns to snow at 1.5 °C or below, and snowfall is measured as meltwater."),
        ["梯田让雨水更容易渗入土里，也让水分蒸发得慢。邻坡在圆圈以北 64 米处。"] =
            ("梯田让雨水更容易下渗，蒸发也更慢。邻坡在绿圈以北 64 米。", "Terraces help rain soak in and slow evaporation. The other slope is 64 m north of the circle."),
        ["这里在北半球，南边更靠近赤道。风从南边吹来，会带来暖空气。风致温差显示风带来的升温或降温。"] =
            ("这里在北半球，南风带来靠近赤道的暖空气。风致温差为正时，风让当地升温。", "A southerly wind brings warmer air from nearer the equator. A positive wind effect means warming."),
        ["暖流会加热水面附近的空气。洋流温差显示它让圈内的气温升高了多少。"] =
            ("暖流加热水面附近的空气。洋流温差显示圈内的升温幅度。", "A warm current heats the air above it. The current effect shows how much warmer the circle gets."),
        ["水流的方向和冷热可以分开改变。寒流也能流向湾内，但它会使附近的空气变凉。"] =
            ("流向相同，水温不同。寒流进入海湾时，附近的空气会变凉。", "A cold current can follow the same path as a warm one. It cools the air over the bay."),
        ["泥土先变湿，草根才开始生长。草甸生物量越高，说明草长得越茂盛。水积得太深，草反而会衰退。"] =
            ("土湿上升后，草根开始生长，草甸生物量随之增加。积水太深，草会衰退。", "As the soil gets wetter, roots grow and meadow biomass rises. Deep water can drown the grass."),
        ["鹿喜欢低盐、少积水的缓坡。每格周围 8 米内，草甸等食源的平均生物量还要达到 28%。这里数的是适合鹿住的格子。"] =
            ("鹿喜欢盐分低、积水少的缓坡。每格周围 8 米内，食源平均生物量达到 28% 才算适宜栖息。", "Deer favor gentle slopes with little salt or standing water. Each habitat cell needs at least 28% average food biomass within 8 m."),
        ["雨水渗进土里需要时间。土湿升起来后，就可以把雨云赶走了。"] =
            ("雨水下渗需要时间。土湿升高后，就可以驱散雨云了。", "Rain takes time to soak in. Once soil moisture rises, clear the clouds."),
        ["下沉的空气抑制降雨。土里的水仍在，随后才会慢慢蒸发。"] =
            ("空气下沉，雨势减弱。留在土里的水会慢慢蒸发。", "Sinking air slows the rain. Water in the soil evaporates gradually."),
        ["雪落在冷地上会越积越厚。记住这时的雪有多厚，再点「融雪」试试。"] =
            ("雪在冷地上越积越厚。记下积雪厚度，再点「融雪」。", "Snow builds up on cold ground. Note its depth before you choose Melt snow."),
        ["热泉只给周围一小块地加热。气温升高后，积雪融成水，周围的冷地还能留住雪。"] =
            ("温泉只加热一小片地。泉边积雪融化，远处冷地仍能留住雪。", "The hot spring warms a small patch. Snow melts nearby and stays on colder ground farther away."),
        ["堤顶升起来后，原来的水会流向四周。等堤顶露出来再动手，回流会更明显。"] =
            ("堤顶升高，水流向四周。等堤顶露出水面再挖，回流会更明显。", "The rising dike pushes water aside. Wait until the top emerges to see the water rush back through the gap."),
        ["挖掉填土，缺口处的地面低于附近的水面，海水就能流回来。"] =
            ("缺口低于周围的水面，海水就能流回来。", "Once the gap dips below the surrounding water level, seawater flows back in."),
        ["草甸长起来后，连片的食源能支持梅花鹿栖息。先记下适合鹿住的格数。"] =
            ("连片的草甸给梅花鹿提供食物。先记下适合鹿住的格数。", "A continuous meadow feeds sika deer. Note how many cells can support them."),
        ["开渠会挖走表土，也会改变坡度和积水。窄沟两侧保住的草甸，仍能给鹿提供食物。"] =
            ("开渠挖走表土，改变坡度和积水。窄沟两侧的草甸仍能给鹿提供食物。", "Digging removes topsoil and changes where water pools. A narrow channel leaves grass for deer on both banks."),

        // Follow-up experiments
        ["再点一下陡坡，看碎土会不会滑走。"] = (null, "Click a steep slope. Does the loose soil slide?"),
        ["按住 Alt 在山顶下切，再看看气温。"] = (null, "Hold Alt to lower the peak. What happens to the temperature?"),
        ["沿着小岛再点几下，把堤岸延长。"] = (null, "Click along the island to extend the dike."),
        ["把雨带挪到山坡，看看水往哪里流。"] = (null, "Move the rain to a hillside. Where does the water go?"),
        ["把镜头拉近，看雪在哪些地方先积起来。"] = ("拉近镜头，看哪里最先积雪。", "Zoom in. Where does snow settle first?"),
        ["重来一次，先让雨自然落几秒，再比较两块坡地。"] = ("重来时先等几秒，让雨自然落下，再比较两坡。", "Let it rain for a few seconds before comparing the slopes."),
        ["从箭头末端反向拖回来，留意温差的正负号。"] = ("从箭头末端往回拖，看看温差是否变号。", "Drag back from the arrow tip. Does the sign change?"),
        ["把起点移到陆地，看看水流还能不能通过。"] = ("从陆地起笔，看看水流还能不能通过。", "Start on land. Can the current get through?"),
        ["换成暖流，沿原路再拖一次，对比两次气温。"] = ("换成暖流，沿原路再拖一次，比较气温。", "Switch to a warm current and repeat the drag. Compare temperatures."),
        ["用滚轮拉近，在草丛里找野花，再翻开图鉴。"] = ("滚轮拉近，找找野花，再翻开图鉴。", "Zoom in to find wildflowers, then open the journal."),
        ["靠近草甸找鹿。栖息地增加后，鹿还需要合适的落脚点。"] = ("拉近镜头找鹿。鹿还需要合适的落脚点。", "Zoom in to look for deer. They need a safe spot to settle."),
        ["雨停后再等几秒，看看土里还留着多少水。"] = ("雨停几秒后，土里还留着多少水？", "Wait a few seconds after the rain stops. How wet is the soil?"),
        ["按住 Alt，用左键抹去热源，看雪能不能重新盖住泉眼。"] = ("按住 Alt，用左键抹去热源，看看雪会不会盖住泉眼。", "Hold Alt and left-click to remove the heat source. Does snow return?"),
        ["把缺口挖宽，留意水深的变化。"] = (null, "Widen the gap and watch the water depth."),
        ["重来一次，按左方括号键缩小开渠半径。两次留下的栖息地差多少？"] = ("按 [ 缩小画笔，能多留几格栖息地？", "Press [ to narrow the brush. How many habitat cells can you keep?"),

        // Measurements
        ["地面高程"] = (null, "Elevation"),
        ["气温"] = (null, "Air temp."),
        ["松散土层"] = (null, "Loose soil"),
        ["水深"] = (null, "Water depth"),
        ["土湿"] = (null, "Soil moisture"),
        ["邻坡土湿"] = (null, "Slope moisture"),
        ["风致温差"] = (null, "Wind effect"),
        ["洋流温差"] = (null, "Current effect"),
        ["雨强"] = (null, "Rain rate"),
        ["雪强"] = (null, "Snow rate"),
        ["积雪厚度"] = (null, "Snow depth"),
        ["草甸生物量"] = (null, "Meadow biomass"),
        ["鹿栖息地"] = (null, "Deer habitat"),

        // Tool names and mode labels
        ["地质"] = (null, "Land"),
        ["气象"] = (null, "Weather"),
        ["人工"] = (null, "Build"),
        ["地震"] = (null, "Quake"),
        ["震碎滑坡"] = (null, "Break rock"),
        ["板块运动"] = (null, "Tectonics"),
        ["挤压隆起"] = (null, "Raise land"),
        ["断层沉降"] = (null, "Lower land"),
        ["温泉热源"] = (null, "Hot spring"),
        ["点设温泉"] = (null, "Add spring"),
        ["消散热源"] = (null, "Remove heat"),
        ["大风"] = (null, "Wind"),
        ["引导季风"] = (null, "Guide wind"),
        ["平息风力"] = (null, "Calm wind"),
        ["锋面雨带"] = (null, "Rain front"),
        ["锋面抬升"] = (null, "Lift air"),
        ["高压干晴"] = (null, "Clear skies"),
        ["下沉抑雨"] = (null, "Stop rain"),
        ["恢复天气"] = (null, "Reset weather"),
        ["洋流"] = (null, "Current"),
        ["引入暖流"] = (null, "Warm current"),
        ["引入寒流"] = (null, "Cold current"),
        ["人工围垦"] = (null, "Add fill"),
        ["筑堤围垦"] = (null, "Build dike"),
        ["挖除疏浚"] = (null, "Remove fill"),
        ["开渠疏浚"] = (null, "Dredge"),
        ["开渠引水"] = (null, "Dig channel"),
        ["梯田固土"] = (null, "Terraces"),
        ["整坡保水"] = (null, "Retain water")
    };
}
