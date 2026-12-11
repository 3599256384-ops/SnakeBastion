using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 《蛇阵围城》—— 蛇控制器 SnakeController
 * ---------------------------------------------------------------------
 * 职责：负责“蛇”的全部行为，包括
 *   1. 读取玩家键盘输入（WASD / 方向键）
 *   2. 输入缓冲（快速连转不吞键）
 *   3. 按固定节拍在格子上移动、增长、撞墙判定
 *   4. 驱动 3D 方块平滑跟随（让格子移动看起来不生硬）
 *   5. 给蛇头 / 身体 / 炮塔染不同颜色
 *   6. 【本版新增】被敌人攻击：节点受伤、血量归零后蛇身断裂
 *
 * 【最重要的设计思想：逻辑层 与 表现层 分离】
 *   - 逻辑层：蛇在“哪个格子”用整数坐标 Vector2Int 表示，所有玩法判定
 *            （移动、碰撞、阻挡、炮塔、伤害）都基于格子，离散、精确、可复现。
 *   - 表现层：屏幕上看到的 3D 方块用 Vector3.Lerp 平滑插值移动，纯粹为了好看，
 *            它不影响任何玩法结果。
 *   好处：玩法稳定好调试，画面可以随便改而不会改坏逻辑。以后把方块换成
 *        美术模型，只动表现层，本脚本逻辑一行都不用改。
 *
 * 术语：继承 MonoBehaviour 表示这是一个“组件(Component)”，要挂在场景的
 *      某个 GameObject 上才能运行；Start / Update 是 Unity 的生命周期函数，
 *      由引擎在固定时机自动调用（Start 开始时一次，Update 每帧一次）。
 * ===================================================================== */
// [DefaultExecutionOrder(-100)]：让本脚本的 Start 排在所有默认顺序(0)的脚本之前。两个原因：
//   1) InitSnake 负责创建初始蛇身，而 EnergyManager.Start 生成能量球时要调 snake.Occupies()
//      避开蛇身。蛇不先建好，能量球就可能生成在蛇身上，甚至开局那一个球直接被蛇头白吃掉。
//      （Unity 的规则是：所有 Start 都在当帧任何 Update 之前执行，但同为默认顺序的脚本
//         Start 谁先谁后是未定义的，所以这里显式指定。）
//   2) 出生位置要按核心格推算，但 CoreManager 是在自己的 Start 里才把“自动取中心”的
//      (-1,-1) 解析成真实格子。本脚本先跑时读到的还是 (-1,-1)，因此 InitSnake 里用与
//      CoreManager 完全相同的中心规则做了兜底（见 InitSnake），两种情况都能算对。
[DefaultExecutionOrder(-100)]
public class SnakeController : MonoBehaviour
{
    [Header("依赖")]   // [Header] 让字段在 Inspector 面板里分组显示，纯展示用
    [SerializeField] GridManager grid;          // 引用场景里的网格管理器，用来做“格子<->世界坐标”转换
    [SerializeField] CoreManager core;          // 引用中央核心，蛇不能进入核心格
    [SerializeField] GameObject nodePrefab;     // 【旧】方块节点预制体；useModelNodes = false 时使用
    [SerializeField] Transform bodyRoot;        // 所有蛇节点的父物体，用于层级整理；留空脚本会自动建一个
    [SerializeField] EnergyManager energy;      // 能量账本：生长要从这里扣能量。留空则在 Start 自动在场景里找一个（见 Start）
    // 【甩尾技能】只用于读取"当前扫摆偏航角"，把视觉表现叠加到蛇身模型上。
    //   技能本身的逻辑（扣能量、判定、伤害、击飞）全在 TailWhipSkill 里 ✓
    //   留空自动找；找不到也不影响蛇的正常移动（技能只是不可用）。
    [SerializeField] TailWhipSkill tailWhip;

    [Header("机械蛇模型（平口切分段）")]
    // 【为什么要三个预制体】蛇头/身/尾造型不同，而生长逻辑里
    //   nodes[0] 永远是头、nodes.Last 永远是尾 —— 按索引选 prefab 即可 ✓
    // 【为什么要单独开关】留一条回退到旧 Cube 的路：
    //   模型出问题时把 useModelNodes 关掉，立刻回到纯色方块，方便对比排查。
    [SerializeField] bool useModelNodes = true;
    [SerializeField] GameObject headPrefab;
    [SerializeField] GameObject bodyPrefab;
    [SerializeField] GameObject tailPrefab;

    // 模型离地高度（世界单位）：平口模型 pivot 在中心，抬高一点让它"坐"在地面上。
    // 美术已在 prefab 里调好尺寸；这里只管高度，不动缩放 ✓
    [SerializeField] float modelViewHeight = 0.4f;

    // 模型朝向：模型蛇是长条形，必须跟着路径转弯；方块转不转都一样，所以旧逻辑没有这一步。
    // 【关键】模型原始朝向沿 +X（平口切时长轴检测出来是 X）。
    //   如果导入后实际朝向不同，改这里的 modelForwardOffset 即可，不用动模型文件 ✓
    [SerializeField] float modelForwardOffset = 0f;

    // 【头/尾各自额外的 Y 轴旋转】（度）
    //   为什么需要：FlatSeg_00（头）与 FlatSeg_13（尾）切自长轴两端，
    //   它们保留着原始朝向 —— 头脸朝 -X、尾尖朝 +X，方向本来相反。
    //   上面统一让 +X 朝移动方向后，头尾会各自反 180° ✗
    //   分别给一个偏移量即可校正，不用改模型文件 ✓
    [SerializeField] float headYawOffset = 180f;
    [SerializeField] float tailYawOffset = 0f;

    // 【身段沿长轴(X)的额外缩放】
    //   平口段长度约 0.45（extent.x=0.225 的两倍），乘 prefab scale.x=1.8 后约 0.9，
    //   比节距(1.2)略短 → 相邻段之间出现空隙 ✗
    //   乘上这个系数把段"拉长"到正好贴住；1.0 = 不额外缩放。
    //   【只影响中段(Body)】头尾保留 prefab 自带缩放，不参与。
    [Range(0.8f, 2f)][SerializeField] float bodyLengthScale = 1.15f;

    [Header("关节连接器（盖住转弯缝隙）")]
    // 【为什么需要】每节模型是刚性长条，转弯时外侧必然张开楔形缝 —— 这是几何问题，
    //   调朝向参数补不平。在每两节之间塞一个关节零件，把缝盖住 ✓
    //   而且机械蛇本来就该有关节，更有机械感。
    [SerializeField] bool useJoints = true;
    // 关节预制体（美术调好尺寸的 pipe_straight 包装）
    // 【为什么用 prefab 而不是代码生成】缩放/朝向这类场景信息必须存在 prefab 里，
    //   代码生成每次都要重算，而且美术调好的值没法保存 ✗
    [SerializeField] GameObject jointPrefab;
    // 关节离地高度：让零件贴在蛇身中轴线上（美术调到 0.2）
    [SerializeField] float jointHeight = 0.2f;
    // 关节朝向微调（度）：pipe_straight 的长轴方向取决于模型本身，
    // 如果摆出来是"横着"的，把这个值改成 90 或 -90 即可 ✓
    [SerializeField] float jointYawOffset = 0f;

    [Header("炮塔小炮台（挂在蛇身上）")]
    // 【为什么是"额外挂一个小模型"，而不是替换整节蛇身】
    //   蛇身节是链式跟随/关节/尺寸体系的一环，替换它会破坏整套已经调好的手感 ✗
    //   额外挂一个独立小炮台，随节点位置移动，玩法与视觉完全解耦 ✓
    [SerializeField] GameObject turretPrefab;
    // 炮台相对蛇身节点的世界高度偏移。
    // 【为什么从 0.35 降到 0.05】之前靠这个把炮台"抬起来"，结果悬空 ✗
    //   现在 Snake_Turret.prefab 里带了实体底座（tower-base），空隙由底座填，
    //   这里只留一点点防止和蛇身表面 Z-fighting ✓
    [SerializeField] float turretHeight = 0.05f;
    // 炮台缩放：0.7 = 比之前(0.5)稍大一点，挂在蛇身上更醒目、比例更好看
    [SerializeField] float turretScale = 0.7f;
    // 炮台朝向微调（度）：不同模型的长轴方向不同，摆歪了就调这个
    [SerializeField] float turretYawOffset = 0f;

    // 【炮塔瞄准转速】（度/秒）—— 0 = 瞬间对准（生硬），越大转得越快。
    //   敌人换位/进入射程时，炮口按这个角速度转过去，而不是"啪"地跳过去 ✓
    //   参考值：360 = 90° 用 0.25 秒，自然；720 = 更快更跟手；180 = 明显缓慢
    [SerializeField] float turretAimTurnSpeed = 360f;

    [Header("自由移动（蛇蛇大作战式）")]
    // 【为什么加这套】格子接力移动每拍瞬间跳 90°，长条形分节模型必然在转角裂开：
    //   外侧张开、内侧重叠，任何朝向参数都补不平 ✗
    //   改成"蛇头连续移动 + 身体沿轨迹采样"后，蛇身是一条连续曲线，段与段天然贴合 ✓
    //
    // 【关键设计：格子没有废弃】
    //   每帧把身体各采样点的世界坐标反推成格子，写回 node.gridPos。
    //   于是 snake.Occupies(cell) / node.gridPos / 敌人 BFS / 炮塔目标 全部照常工作，
    //   只有"蛇怎么动、身体怎么摆"换成了连续模型 ✓
    [SerializeField] float moveSpeed = 1.6f;            // 前进速度（世界单位/秒，1 格 = 1 单位）

    [Header("冲刺（W 键，消耗能量）")]
    // 【为什么加冲刺】蛇是自动前进的，玩家只能转向。加一个"花能量换速度"的能力，
    //   让"能量"这个资源多一个消耗出口，也给被围住时留一条生路 ✓
    //
    // 【速度为什么改成曲线而不是阶跃】（本次改动核心）
    //   阶跃 = 按 W 瞬间 ×3.5，0.6 秒后又瞬间掉回 1.0 →
    //     视觉上像"被弹射出去又急刹"，非常割裂 ✗
    //   曲线 = 1.0 → 峰值 → 缓慢回落到 1.0，速度连续变化，像真的"冲出去再滑行" ✓
    //   曲线形状见 DashSpeedMultiplier()：前 dashRiseRatio 时间线性升到峰值，
    //   之后按缓出曲线降到 1.0（默认前 25% 加速、后 75% 衰减，峰值短暂、尾段绵长）。
    [SerializeField] float dashSpeedMultiplier = 3.5f;   // 峰值倍速
    [SerializeField] float dashDuration = 0.6f;          // 一次冲刺总时长
    [SerializeField] int dashCost = 1;                   // 一次冲刺消耗多少能量
    // 加速段占总时长的比例：0.25 = 前 25% 冲上峰值，后 75% 滑行衰减。
    // 越小越"瞬间爆发"、越大越"慢慢提速"。
    [Range(0.05f, 0.8f)][SerializeField] float dashRiseRatio = 0.25f;
    // 是否给蛇头自动加"冲刺风效"（拖尾 + 速度粒子）。
    //   纯视觉、不影响手感；想关掉对比就取消勾选 ✓
    [SerializeField] bool useDashVFX = true;

    [Header("冲刺撞击（咬敌人）")]
    // 【冲刺时撞到敌人】：不后退、不眩晕，改为咬伤敌人 + 继续前进
    //   非冲刺状态保持原逻辑（撞到就后退）
    [SerializeField] int dashDamage = 3;                 // 咬一口的伤害（普通兵 8 血 → 3 口咬死）
    // 撞击粒子：数量偏多、颜色暖橙红，像"咬出血花"
    [SerializeField] Color dashHitColor = new Color(1f, 0.45f, 0.2f, 1f);
    [SerializeField] int dashHitParticles = 22;
    // 找附近敌人用的复用缓冲区（避免每帧 new List 制造 GC）
    readonly List<EnemyAI> dashHitBuffer = new List<EnemyAI>();
    // 【本次冲刺已经咬过的敌人】用来去重，保证同一只敌人一次冲刺只挨一口。
    //   为什么需要：冲刺 0.6 秒 ≈ 36 帧，碰撞检测每帧都跑，
    //   不去重的话同一只敌人会被连续咬 36 次 → 一碰就死 ✗
    readonly HashSet<EnemyAI> dashHitEnemies = new HashSet<EnemyAI>();
    // 【冲刺风效的全部参数】放在这里而不是 SnakeDashVFX 上，是因为：
    //   蛇头是运行时 Instantiate 的，风效组件也只能运行时 AddComponent，
    //   它的 Inspector 在编辑期根本不存在 → 没法预先调参 ✗
    //   放到 SnakeController（场景对象）上，就能在 Inspector 里持久调，并由代码传入 ✓
    [Header("冲刺风效（粒子）")]
    [SerializeField] SnakeDashVFX.Config dashVFX = SnakeDashVFX.Config.Default;

    // 运行时创建的冲刺风效物体（场景根节点，不在蛇头下）
    GameObject dashVFXObj;

    float dashTimer;                                     // > 0 表示正在冲刺
    float dashTotal;                                     // 本次冲刺总时长（算进度用）

    // 【蛇头转向速度】（度/秒）—— 坦克式 A/D 转向。
    //   蛇自动前进、不能后退，所以 W/S 没有意义；只保留 A 左转 / D 右转。
    //   按住 A/D 时蛇头以这个角速度持续旋转，松手就保持当前方向直行 —— 这才是"蛇"的操控 ✓
    //   转得慢 → 轨迹平缓 → 各节切向差小 → 模型不裂 ✓
    //   【调参方向】觉得转得慢 → 调大；急转时模型裂 → 调小
    [SerializeField] float headTurnSpeed = 125f;

    // 【转向输入平滑】把键盘的 -1 / 0 / 1 平滑成模拟量，
    //   让"按下开始转 / 松手停止转"不生硬，接近摇杆的柔和感但不失响应。
    [SerializeField] float turnInputSmooth = 10f;

    [SerializeField] float bodySpacing = 1.0f;         // 身体每节间距（世界单位）：= 1 格
    // 【身体跟随强度】越大贴得越紧。
    //   100 = 几乎零延迟，但蛇短时整条像一根直线（没有弯曲感）✗
    //   35  = 留一点自然拖尾，转弯能看出蛇形 ✓（本次按玩家反馈调低）
    //   可在 Inspector 里慢慢试：越小越软，10 以下会明显拖沓。
    [SerializeField] float bodyFollowSharpness = 35f;

    // 【驻守时冻结身体跟随】（玩家要求）
    //   按住 Shift 时身体不再跟随蛇头，位置完全保持不变 →
    //   能保持住当前弯曲的"S 形"姿态，而不是被拉成一条直线 ✓
    //   松开 Shift 后自动恢复跟随（身体会平滑追上去）。
    //   想对比效果就取消勾选。
    [SerializeField] bool freezeBodiesWhileStationary = true;

    [Header("生长动画（新节慢慢拉长）")]
    // 【为什么需要】旧逻辑是 CreateNode 后新节立刻以全尺寸出现 → "啪"地多一节，很突兀 ✗
    //   改成：新节从"几乎为 0 的缩放"在 growAnimDuration 秒内长到正常尺寸，
    //   视觉上就是身体末端慢慢被拉长出来 ✓
    [SerializeField] float growAnimDuration = 0.35f;
    // 起始缩放比例：0 = 完全看不见（推荐），0.3 = 从一个小节开始冒出来
    [Range(0f, 1f)][SerializeField] float growStartScale = 0.05f;

    [SerializeField] float trailMemory = 6f;           // 轨迹只保留"够身体用 + 这么多余量"的长度
    // 自碰撞豁免：蛇头身后这么多节不参与自碰撞判定。
    //   为什么需要：自由移动时头紧贴自己身体转弯，按格判会立刻撞到自己 ✗
    [SerializeField] int selfCollisionSkip = 3;

    // 【碰撞半径】（世界单位）：蛇头和敌人各用一个圆来做碰撞。
    //   为什么用圆而不是格子：连续、无抖动，斜着贴边滑行也顺滑 ✓
    //   0.42 ≈ 半个格子略小，这样视觉上"刚好贴上"才判定碰撞，不会看着还差一点就撞了
    [SerializeField] float headRadius = 0.42f;
    [SerializeField] float enemyRadius = 0.35f;

    // ===== 蛇身 vs 核心：只取消"朝核心"的分量 =====
    // 【设计思路】身体跟随蛇头时，如果这一帧的位移会让它钻进核心，
    //   就把位移**分解成两个分量**：
    //     · 朝核心方向的分量 → 直接丢弃（这一步不往里走）✓
    //     · 切向 / 其他方向的分量 → 照常生效（身体继续贴着核心侧向滑动）✓
    //   效果就像"蛇身被核心外墙挡住、顺着墙滑过去" —— 而不是整条蛇停死或变形。
    //
    // 【为什么不用前两版的做法】
    //   ① 强推位置到核心外 → 节间距被外力改掉，整条蛇被拉变形 ✗
    //   ② 头提前挡住 → 蛇贴着核心时手感像卡死，而且身体照样能挤进去 ✗
    //   现在只改"这一帧的位移方向"，间距由跟随逻辑自己维持 ✓
    [SerializeField] bool bodySlideOnCore = true;
    // 身体的核心附加半径（身段模型长约 0.9，中心离边界 0.35 时基本不露出来）
    [SerializeField] float bodyCoreRadius = 0.35f;

    // ===== 蛇身被拉开 → 禁止转向（防脱节）=====
    // 【问题】贴墙转弯时，头在转弯而身体被墙卡住 → 头身距离被越拉越长 → 超过视觉极限就脱节 ✗
    // 【修法】每帧测量"最大节距"，一旦超过上限就禁止转向，等身体跟上再恢复 ✓
    //
    // 【上限是怎么精确算出来的】（几何关系，不是拍脑袋）
    //   身段实际长度 = 网格 0.4510 × prefab.scale.x 1.8 × bodyLengthScale 1.15 = 0.9335 → 半长 0.4667
    //   关节实际长度 = Snake_Joint.scale.z 1.25                        → 半长 0.6250
    //   关节放在两节中点，要盖住"身段端面与关节端面之间"的缝：
    //     关节跨度 = D/2 ± 0.6250
    //     身段端面在 0.4667 和 D − 0.4667
    //   两条件同时满足 → D ≤ 2 × (0.6250 + 0.4667) = 2.1835（零重叠的绝对极限）
    //   所以"1.82 倍节距"是数学上限，超过必然露缝。
    //   实际取 **1.5 倍**（D=1.8，关节仍重叠 0.19）留余量，
    //   因为转弯时关节是直的、身段是斜的，实际覆盖比直线计算要差一些。
    [SerializeField] bool freezeTurnWhenStretched = true;
    // 允许的最大节距（世界单位）。
    // 【默认 1.35】不是拍脑袋：bodySpacing = 1.2，正常跟随下硬约束保证节距精确等于 1.2；
    //   超过 1.35 说明"头身正在被拉扯"（滑动/转弯导致），此时节距仍在关节覆盖范围内
    //   （关节半长 0.625 + 身段半长 0.467 = 1.092 是零重叠极限 D/2 ≤ 1.092 → D ≤ 2.18），
    //   但**已经出现可见拉伸**，所以这个值只是"开始限制转向"的预警线，
    //   不是"脱节线" —— 真正脱节在 D > 2.18。
    // 【想更早限制就调小】比如 1.25；想更宽松就调大到 1.6。
    [SerializeField] float maxBodyStretch = 1.35f;
    // 恢复转向前要"缓一缓"的时间（秒），避免刚压下去又立刻拉伸导致反复抖动
    [SerializeField] float stretchRecoverDelay = 0.15f;

    [Header("移动参数")]
    [SerializeField] float nodeScale = 0.8f;        // 每个方块的世界尺寸；0.8 < 1，相邻方块间留一点缝，看得清节
    [SerializeField] float normalNodeHp = 3f;       // 普通蛇身节点血量；破坏者咬(1/秒)3秒断、普通兵啃(0.5/1.5秒)约9秒

    [Header("血量视觉（受伤慢慢缩小）")]
    // 【为什么用"尺寸"表达血量】玩家反馈：被打了不知道还剩多少血。
    //   让蛇身按健康度逐渐缩小，一眼就能看出"这节快断了"，比闪红更有持续可读性 ✓
    //   头 / 身 / 尾 都适用 —— 整条蛇的受损状态一目了然。
    [SerializeField] bool useHpShrink = true;
    // 血量降到 0 时缩到原尺寸的比例（0 = 完全消失，0.25 = 缩到 1/4 再被咬断）
    [Range(0f, 0.6f)][SerializeField] float minHpScale = 0.15f;
    // 缩放变化速度：越大跟得越紧，越小越"慢慢缩小"（指数平滑，帧率无关）
    [SerializeField] float hpShrinkSmooth = 4f;
    [SerializeField] bool waitForFirstInput = true; // true=开局蛇静止，等玩家按第一个键才启动，避免开局自动撞墙

    [Header("输入缓冲 Input Buffering")]
    [SerializeField] int maxBuffer = 3;          // 缓冲队列最多存几个方向，防止堆积过时指令
    [SerializeField] float inputLifetime = 0.6f; // 一个按键指令的有效时长（秒）；超过还没执行就丢弃

    [Header("生长（DEV-001）")]
    // 生长 1 节消耗的能量。对应经济设计“1 能量 / 1 节”，因此不写死在代码里，
    // 以后调平衡（比如涨到 2 能量 / 节）只改 Inspector，不用重新编译。
    [SerializeField] int growCost = 1;

    [Header("炮塔（DEV-003）")]
    // 把一个蛇身节点升级成炮塔的能量消耗。
    // 经济设计：3 能量 / 座 ≈ 少长 3 节城墙，逼玩家在“变长”和“火力”之间取舍。
    [SerializeField] int turretCost = 3;
    // 点选半径（世界单位）：鼠标射线与地面相交的点，离某个方块中心多近才算“点中了它”。
    // 方块是 0.9 大小（nodeScale），半径 0.7 刚好覆盖整个可见方块，又不会误点到隔壁格。
    [SerializeField] float turretClickRadius = 0.7f;
    // 悬停高亮颜色：按 E 进入“待命”后，鼠标指着的那一节如果真能建造就会亮成这个颜色。
    // 为什么需要它：现在“点空地”也会退出待命，所以点之前必须能看清自己指着哪一节。
    [SerializeField] Color turretHoverColor = new Color(1f, 1f, 0.45f);

    [Header("碰撞眩晕（统一机制）")]
    // 撞到任何东西都一样处理：先拒绝进入（本拍一定不动），再按下面两个时长进入眩晕 ——
    // 眩晕期间逻辑节拍完全不推进、蛇头变成警示色、HUD 显示晕在了什么上。
    // —— 撞地形类：地图边界 / 自己的身体 / 核心。
    //    0.2 秒：短促但看得见（60fps 下约 12 帧），给玩家“这里进不去”的即时反馈。
    //    ⚠ 总停顿不止 0.2 秒：眩晕结束后还要再等满一个逻辑节拍（moveInterval）才走，
    //      所以撞墙的总停顿 ≈ 0.2 + 0.35 ≈ 0.55 秒。想更轻填 0.1，想更明显填 0.35（总停顿约 0.7 秒）。
    [SerializeField] float terrainStunDuration = 0.2f;
    // —— 撞敌人：活物接触给更重的惩罚，逼玩家绕路或用炮塔清场（同样要加上 moveInterval 的等待）。
    [SerializeField] float enemyStunDuration = 0.6f;
    // 眩晕期间蛇头的颜色（淡红）：最直观的"为什么这一拍按方向键不动"反馈
    [SerializeField] Color stunColor = new Color(1f, 0.45f, 0.45f);

    [Header("碰撞后退 + 摆头（防卡死）")]
    // 【为什么要后退】蛇是自动前进的，撞到实体后如果只是"停住"，
    //   蛇头会一直贴着敌人/墙；玩家按 A/D 转向时下一帧又撞上 → 永久卡死 ✗
    //   撞到后沿"前进方向的反方向"弹回一段距离，腾出空间，玩家才有机会转出去 ✓
    [SerializeField] float knockbackDistance = 1.5f;
    // 后退动画时长（秒）：不是瞬移，而是短时间内平滑后移，配合摆头像"被撞了一下"
    [SerializeField] float knockbackDuration = 0.25f;
    // 摆头幅度（度）：眩晕期间蛇头左右晃，模拟被撞得发懵
    [SerializeField] float stunHeadWobbleDeg = 18f;
    // 摆头频率（每秒来回几次）
    [SerializeField] float stunHeadWobbleFreq = 6f;

    [Header("出生位置")]
    // 蛇头出生格。(-1,-1) = 自动：核心正下方 spawnGap 格，身体继续向下排开（保持“头朝上、面向核心”）。
    // 想固定开局阵型时，在 Inspector 里填具体格子即可覆盖自动值。
    [SerializeField] Vector2Int spawnHeadGrid = new Vector2Int(-1, -1);
    // 自动出生时蛇头与核心之间的格距：2 = 中间空 1 格（不会一出生就贴脸核心）。
    [SerializeField] int spawnGap = 2;

    [Header("霓虹颜色")]
    [SerializeField] Color headColor = new Color(0.4f, 1.0f, 0.4f);  // 蛇头=亮绿
    [SerializeField] Color bodyColor = new Color(0.3f, 0.9f, 1.0f);  // 普通身体=青
    [SerializeField] Color tailColor = new Color(0.3f, 0.9f, 1.0f);  // 蛇尾（默认同身体，以后挂蛇尾建模/改色）
    [SerializeField] Color towerColor = Color.yellow;                // 炮塔节点=金（炮塔系统扩展时用）

    [Header("受击反馈")]
    // 蛇身节点血量越低越偏向这个颜色（受损色）。
    // 为什么需要：敌人啃断一节要 9 秒，如果画面上毫无提示，玩家看不出“墙正在被啃”，
    // 也就无法决定是去救还是弃守 —— 逻辑状态必须让玩家看得见。
    [SerializeField] Color damagedNodeColor = new Color(0.55f, 0.18f, 0.12f);
    // 被咬到的那一瞬间整节闪一下的颜色（受击闪红），让"正在被啃"这件事即时可见
    [SerializeField] Color hitFlashColor = Color.white;
    // 闪红持续时长（秒）。0.2 左右：原来的 0.12 太短，贴图模型上几乎捕捉不到 ✗
    [SerializeField] float hitFlashDuration = 0.22f;

    /// <summary>一条被缓冲的转向指令：方向 + 按下的时间戳</summary>
    struct BufferedInput
    {
        public Vector2Int dir;   // 想要转向的方向（上下左右，单位向量）
        public float time;       // 按下时的 Time.time，用于判断是否过期
    }

    readonly List<SnakeNode> nodes = new List<SnakeNode>(); // 蛇的逻辑节点列表，索引 0 是蛇头，往后依次是身体
    readonly List<BufferedInput> buffer = new List<BufferedInput>(); // 待执行的转向指令队列（先进先出）
    Vector2Int moveDir = Vector2Int.up;  // 当前“实际”移动方向；注意与缓冲队列里的“意图方向”区分
    float stunTimer;                     // 碰撞眩晕剩余时间：>0 = 正在眩晕，此时逻辑节拍完全不推进（撞地形或撞敌人都可能触发）
    // ===== 碰撞后退 / 摆头状态 =====
    // knockbackRemaining：本次后退还剩多少距离没走完（>0 表示正在后退）
    // knockbackDir：后退方向（撞上那一瞬的 -moveDirSmooth）
    // stunElapsed：本次眩晕已经过了多久，用来驱动摆头正弦波
    float knockbackRemaining;
    Vector3 knockbackDir;
    float stunElapsed;
    // 【被拉伸状态】当前最大节距是否超限，以及"已恢复"的持续时间
    //   为什么要计时：刚恢复就允许转向的话，下一帧又会拉超限 →
    //   转/不转高频切换，手感像抽搐 ✗ 必须稳定一小段时间再放行。
    bool bodyStretched;
    float stretchOkTimer;
    // 配置告警只提示一次
    bool stretchWarned;
    int growthPending;                   // 待增长的节数：点按 Space 扣费成功后 +1（DEV-001），之后移动时真正长出
    bool gameStarted;                    // 玩家是否已经按过第一个键（配合 waitForFirstInput）
    bool blockHandled;                   // 当前这次“前方被挡”是否已处理过，避免每帧重复触发
    bool stationary;                     // 本帧是否按住驻守键（Shift）；由 ReadStationaryInput 每帧刷新（DEV-002）
    bool turretEditMode;                 // 炮塔编辑“待命”状态（E 键）；待命期间点一次左键即消费掉（成败都会退出）
    int hoverNodeIndex = -1;             // 鼠标当前指着、且“真能建造”的节点索引（-1 = 没有）；用于悬停高亮

    // 【是否还有尾巴】
    //   尾巴被敌人咬断后设为 false：此时最后一节保持"身段"模型，不再强行补一个尾巴 ✗
    //   （旧行为是 SyncNodeModels 永远把最后一节改成尾巴 → 尾巴"又接回去了"）
    //   下次生长时，新长的那一节直接作为尾巴，hasTail 恢复 true ✓
    //   只有"只剩蛇头"才算失败，没有尾巴但还有身段可以正常游戏。
    bool hasTail = true;

    // ===== 自由移动的运行时状态 =====
    Vector3 headWorld;                  // 蛇头当前世界位置（y = 离地高度）
    // 【坦克式转向】turnInputTarget 是本帧按键意图（-1 左 / 0 直 / +1 右），
    //   turnInput 是平滑后的值；蛇头每帧按 turnInput * headTurnSpeed 旋转当前朝向。
    float turnInputTarget;
    float turnInput;
    Vector3 moveDirSmooth;              // 当前朝向单位向量（世界 XZ 平面）
    // 蛇头轨迹（索引 0 = 最新）。存的是"头走过的点"，身体各节按弧长在这条线上采样。
    // 【为什么用轨迹而不是"每节跟着前一节"】跟着前一节会累积误差、转弯半径不一致，越靠后越歪 ✗
    //   轨迹采样是"按固定弧长取点"，所以不管怎么转，每节间距恒定、蛇身长度稳定 ✓
    readonly List<Vector3> trail = new List<Vector3>();
    // 关节物体列表（索引与 nodes 对应；index 0 = 头，没有关节所以是 null）
    // 【为什么单独存】关节不再挂在蛇身节点下（避免受父级缩放影响），
    //   所以必须自己记引用，才能在 ApplyNodeTransforms 里逐帧摆放 ✓
    readonly List<GameObject> joints = new List<GameObject>();
    // 炮台物体列表（索引与 nodes 对应；非炮塔节点为 null）。
    // 【为什么不挂在 node.view 下】SyncNodeModels 换角色时会 Destroy 旧 view，
    //   挂在一起会被连带销毁；独立物体 + 自己记引用才稳 ✓
    readonly List<GameObject> turretViews = new List<GameObject>();
    float trailTotalLength;             // trail 相邻点累计的总弧长（用于判断要不要裁剪）
    bool freeMoveInitialized;           // 首次进入自由移动时，用当前格心初始化头位置/朝向

    // 着色器属性 ID。材质里“基础颜色”属性名是 "_BaseColor"；
    // 用 PropertyToID 预先换成整数 ID，比每次传字符串更快（热路径优化小习惯）。
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

    // 颜色属性名的候选集合：不同来源的模型用不同 shader，属性名不一样。
    //   · URP Lit（fbx 导入）        → _BaseColor
    //   · glTF/PbrMetallicRoughness  → baseColorFactor
    //   · Built-in Standard          → _Color
    // 只设 _BaseColor 的话，glb 模型（机械蛇）**完全不会闪红** ✗
    // 不相干的 shader 会忽略不认识的属性，所以全设一遍没有副作用 ✓
    static readonly int[] ColorPropertyIds =
    {
        Shader.PropertyToID("_BaseColor"),
        Shader.PropertyToID("baseColorFactor"),
        Shader.PropertyToID("_Color"),
    };

    MaterialPropertyBlock mpb;   // 用来在“不复制材质”的前提下改单个方块颜色，见 RefreshAppearance

    // 闪红用的纯色覆盖材质（全局共享一份，懒创建）。
    // 【为什么要它】glTF 贴图材质用 MPB 改颜色是乘性的，偏暗金属贴上红色几乎看不出来 ✗
    //   换成一个不吃贴图的纯色 Unlit 材质，闪红才明显可见 ✓
    static Material flashMaterial;

    /// <summary>取（必要时创建）闪红覆盖材质。用 URP Unlit，找不到就退回 Standard。</summary>
    Material GetFlashMaterial()
    {
        if (flashMaterial != null) return flashMaterial;

        Shader sh = Shader.Find("Universal Render Pipeline/Unlit");
        if (sh == null) sh = Shader.Find("Unlit/Color");
        if (sh == null) sh = Shader.Find("Standard");

        flashMaterial = new Material(sh) { name = "SnakeHitFlash" };

        // 常见颜色属性都设一遍，保证不同 shader 下都能显示红色
        flashMaterial.SetColor("_BaseColor", hitFlashColor);
        flashMaterial.SetColor("_Color", hitFlashColor);
        flashMaterial.SetColor("baseColorFactor", hitFlashColor);

        return flashMaterial;
    }

    #region 初始化（引擎在游戏开始时自动调用一次）

    void Start()
    {
        mpb = new MaterialPropertyBlock();

        // 如果没在 Inspector 指定父物体，就新建一个空物体当容器，让 Hierarchy 保持整洁
        if (bodyRoot == null)
        {
            var go = new GameObject("SnakeBodyRoot");
            go.transform.SetParent(transform, false); // false=保持局部坐标，不保留世界位移
            bodyRoot = go.transform;
        }

        // 能量账本没在 Inspector 接线时自动找一次：
        // 场景是本次改动之前建的，新加的序列化字段在 YAML 里不存在 → 载入时会是 null，
        // 所以这里必须兜底，否则一按 Space 就空引用。找到之后仍可在 Inspector 手动指定覆盖。
        if (energy == null) energy = FindObjectOfType<EnergyManager>();
        if (energy == null)
        {
            Debug.LogWarning("SnakeController：场景里没找到 EnergyManager，Space 生长不可用（请给 energy 字段接线）。");
        }

        // 甩尾技能：找不到就说明场景没挂这个组件，技能不可用但蛇照常能动 ✓
        if (tailWhip == null) tailWhip = FindObjectOfType<TailWhipSkill>();

        InitSnake();
    }

    /// <summary>
    /// 创建初始蛇：长度 3，位于核心正下方、蛇头朝上（moveDir 默认 up），与核心留一格空隙。
    /// 出生位置由核心格推算，不写死坐标——15×15 核心在 (7,7) 时是蛇头 (7,5)、身体 (7,4)(7,3)；
    /// 换成 29×29 核心在 (14,14) 时自动变成蛇头 (14,12)、身体 (14,11)(14,10)，
    /// 改地图尺寸不需要再动这段代码（这就是 DEV-004 能纯靠 Inspector 配置完成的前提）。
    /// </summary>
    void InitSnake()
    {
        Vector2Int coreGrid = core != null ? core.CoreGrid : new Vector2Int(-1, -1);

        // 兜底：核心格还没被解析（或场景里压根没有 CoreManager）时，用与 CoreManager 完全相同的
        // “自动取地图中心”规则算一遍，保证出生点永远在地图内、且贴着地图中心。
        if (coreGrid.x < 0) coreGrid = new Vector2Int((grid.Width - 1) / 2, (grid.Height - 1) / 2);

        Vector2Int head = spawnHeadGrid.x >= 0
            ? spawnHeadGrid                                                  // Inspector 指定了固定出生点
            : new Vector2Int(coreGrid.x, coreGrid.y - spawnGap);             // 自动：核心下方 spawnGap 格

        for (int i = 0; i < 3; i++)
        {
            // 头在 head，身体依次向下排：即头在上方、身体向下排列，头朝向核心
            CreateNode(new Vector2Int(head.x, head.y - i));
        }
        SyncNodeModels();   // 初始 3 节：第 0 个换成头模型、最后一个换成尾模型
        RefreshAppearance();
    }

    /// <summary>
    /// 创建一个蛇节点：既生成 3D 视觉物体(表现)，也保存逻辑数据。
    /// 返回的节点追加到 nodes 末尾（旧行为完全保留）。
    ///
    /// animate：是否播放"慢慢拉长"的生长动画。
    ///   · 初始化 / 被咬断后重建角色 → false（不需要凭空长出来）
    ///   · 玩家花能量长一节     → true（要从 0 缩放到全尺寸）
    /// </summary>
    SnakeNode CreateNode(Vector2Int pos, bool animate = false)
    {
        GameObject view = CreateView(pos, SnakeNodeRole.Body);
        var node = new SnakeNode(pos, view, SnakeNodeType.Normal, normalNodeHp);

        // 记下"长成后的缩放"：生长动画每帧在这上面乘进度系数。
        // 【为什么现在记】CreateView 里已经把 bodyLengthScale 等尺寸调好了，
        //   此刻的 localScale 就是最终目标值 ✓
        node.baseScale = view.transform.localScale;
        node.growT = animate ? 0f : 1f;

        nodes.Add(node);
        return node;
    }

    /// <summary>
    /// 生成一个视觉物体。
    ///
    /// 【模型版 vs 旧 Cube 版的三点差异】（接入平口机械蛇时踩过的坑）
    ///   ① 按角色选 prefab：头 / 身 / 尾各一个，不再是单一 Cube
    ///   ② 【不覆盖 localScale】美术已经在 prefab 里把尺寸调好了，
    ///      再乘 nodeScale=0.8 会把尺寸全打乱 ✗
    ///   ③ 模型版不染色，见 RefreshAppearance 里的 useModelNodes 分支
    ///
    /// 【为什么留回退】把 useModelNodes 关掉，立刻回到原来的纯色方块，
    ///   模型出问题时不用改代码就能对比排查 ✓
    /// </summary>
    GameObject CreateView(Vector2Int pos, SnakeNodeRole role)
    {
        GameObject prefab = nodePrefab;   // 兜底：旧 Cube
        bool model = useModelNodes;

        if (model)
        {
            prefab = role == SnakeNodeRole.Head ? headPrefab
                   : role == SnakeNodeRole.Tail ? tailPrefab
                   : bodyPrefab;
            if (prefab == null) prefab = bodyPrefab;   // 缺哪个用身段兜底
            if (prefab == null) { prefab = nodePrefab; model = false; }
        }

        GameObject view = Instantiate(prefab, bodyRoot);

        if (!model)
        {
            // 旧行为：方块统一缩放
            view.transform.localScale = Vector3.one * nodeScale;
        }
        else if (role == SnakeNodeRole.Body)
        {
            // 【把身段沿长轴(X)拉长，消除段间空隙】
            //   只改 X：Y/Z 控制粗细，动了会变胖；X 才是"长度"方向 ✓
            //   用 Vector3.Scale 保持 prefab 自带的 Y/Z 尺寸 ✓
            Vector3 s = view.transform.localScale;
            s.x *= bodyLengthScale;
            view.transform.localScale = s;
        }
        // 头/尾：保留 prefab 自带的 localScale，绝不覆盖

        // ---- 关节连接器 ----
        // 【注意】关节**不在这里创建**，统一由 EnsureJoints() 管理。
        //   原因：CreateView 只在"角色变化"时调用，而关节需要"每个非头节点都有一个"，
        //   两者时机不同。放在这里会导致角色没变的节点永远没有关节 ✗
        //   关节是 bodyRoot 下的独立物体（不挂在 view 下），避免受蛇身节点缩放影响 ✓

        view.transform.position = GridWorld(pos);
        return view;
    }

    /// <summary>
    /// 节点集合变化后（初始化 / 生长 / 断裂），把每个节点的视觉物体
    /// 校正成它"当前角色"对应的 prefab。
    ///
    /// 【为什么必须做】生长是"插在尾之前"，被咬断是"删掉后半段"，
    ///   都会让原本是身/尾的节点变成新的头或尾。只在创建时选一次角色会错 ✗
    ///
    /// 【实现】角色没变的节点不动；变了才销毁旧 view、按新角色重建，
    ///   并把新 view 接回 node.view（逻辑数据 hp / 计时器全部保留）。
    /// </summary>
    void SyncNodeModels()
    {
        if (!useModelNodes) return;

        // 【先把所有旧关节清掉，再重建】
        //   因为 CreateView 里会给非头节点新建关节，如果不清旧的就每同步一次多一批 ✗
        ClearJoints();

        int last = nodes.Count - 1;
        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];

            // 【没有尾巴时，最后一节仍是身段】
            //   旧逻辑无条件把 i==last 设为 Tail，于是尾巴被咬掉后
            //   "新的最后一节"立刻又变成尾巴 → 视觉上尾巴重新接上了 ✗
            //   现在只有 hasTail=true 才允许出现尾巴 ✓
            SnakeNodeRole want = (i == 0) ? SnakeNodeRole.Head
                              : (i == last && hasTail) ? SnakeNodeRole.Tail
                              : SnakeNodeRole.Body;

            if (node.role == want && node.view != null) continue;   // 已是正确角色：跳过

            // 换模型：位置和朝向先不设，UpdateViews 下一帧会按 fromGridPos 插值摆好
            if (node.view != null)
            {
                // 【换 view 前先把材质恢复】如果这节正在闪红，sharedMaterial 已被换成纯红，
                //   不恢复就销毁，下一帧 RefreshAppearance 会拿 flashOriginalMat 往新 view 上套，
                //   而那记的是旧 view 的材质 → 颜色错乱 ✗
                if (node.flashOriginalMat != null)
                {
                    Renderer oldR = node.view.GetComponent<Renderer>();
                    if (oldR != null) oldR.sharedMaterial = node.flashOriginalMat;
                    node.flashOriginalMat = null;
                }
                Destroy(node.view);
            }
            node.view = CreateView(node.gridPos, want);
            node.role = want;

            // 【同步缩放基准】换了角色 prefab，尺寸可能不同（头/身/尾各自调过），
            //   生长动画的目标缩放必须跟着更新，否则新节点会停在旧尺寸 ✗
            //   注意：只在角色真的变了时执行（上面 continue 跳过的不受影响）。
            node.baseScale = node.view.transform.localScale;
        }

        // 角色都没变的节点也要补关节（上面 continue 跳过了它们的 CreateView）
        EnsureJoints();
        // 节点数量可能变化（生长/断裂），同步炮台列表
        SyncTurretViews();
    }

    /// <summary>
    /// 保证炮台列表与节点列表一一对应：
    ///   · 是炮塔节点但还没炮台 → Instantiate 一个
    ///   · 不是炮塔节点却有炮台（被咬断/降级）→ 销毁
    ///   · 列表长度跟随 nodes.Count
    /// 【调用时机】节点集合变化的 SyncNodeModels，以及每帧 ApplyNodeTransforms 里摆放。
    /// </summary>
    void SyncTurretViews()
    {
        if (turretPrefab == null) return;

        while (turretViews.Count < nodes.Count) turretViews.Add(null);
        while (turretViews.Count > nodes.Count)
        {
            int last = turretViews.Count - 1;
            if (turretViews[last] != null) Destroy(turretViews[last]);
            turretViews.RemoveAt(last);
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            bool isTurret = nodes[i].type == SnakeNodeType.Tower;

            if (isTurret && turretViews[i] == null)
            {
                GameObject go = Instantiate(turretPrefab, bodyRoot);
                go.name = "Turret";
                go.transform.localScale = Vector3.one * turretScale;
                turretViews[i] = go;
            }
            else if (!isTurret && turretViews[i] != null)
            {
                Destroy(turretViews[i]);
                turretViews[i] = null;
            }
        }
    }

    /// <summary>销毁所有关节物体并清空列表。</summary>
    void ClearJoints()
    {
        for (int i = 0; i < joints.Count; i++)
        {
            if (joints[i] != null) Destroy(joints[i]);
        }
        joints.Clear();
    }

    /// <summary>
    /// 确保每两节之间都有对应关节；缺的补上。
    ///
    /// 【关节索引语义（本次修正）】
    ///   joints[i] = 连接 **节点 i 与节点 i+1** 的那个关节。
    ///   所以关节数量 = nodes.Count - 1，索引 0..Count-2。
    ///   ★ joints[0] 就是"蛇头(0) 与 第一节(1)"之间的关节 —— 上一版从 i=1 开始建，
    ///     把 joints[0] 留空了，于是头与第一节之间永远没有连接 ✗（玩家反馈的问题）
    ///
    /// 【为什么要单独做】SyncNodeModels 里角色没变的节点会 continue 跳过 CreateView，
    ///   那些节点就不会建关节 —— 如果之前 ClearJoints 清掉了，它们就永远没有关节 ✗
    /// </summary>
    void EnsureJoints()
    {
        if (!useModelNodes || !useJoints || jointPrefab == null) return;

        // 目标数量 = 节点数 - 1（每两节之间一个）
        int need = Mathf.Max(0, nodes.Count - 1);

        // 多了就删掉尾部多余的（被咬断时节点减少）
        while (joints.Count > need)
        {
            int last = joints.Count - 1;
            if (joints[last] != null) Destroy(joints[last]);
            joints.RemoveAt(last);
        }

        // 少了就补
        while (joints.Count < need) joints.Add(null);

        for (int i = 0; i < need; i++)
        {
            if (joints[i] != null) continue;

            GameObject jointGO = Instantiate(jointPrefab, bodyRoot);
            jointGO.name = "Joint";
            joints[i] = jointGO;
        }
    }

    #endregion

    #region 每帧更新（引擎每帧自动调用，约每秒 60 次）

    void Update()
    {
        // 1) 先读这一帧的输入：转向（进缓冲队列）、生长预约（Space）、驻守状态（Shift）、炮塔编辑（E/左键）
        ReadInput();
        ReadGrowInput();
        ReadStationaryInput();
        ReadTurretInput();

        // 1.5) 眩晕倒计时（统一的碰撞惩罚）：在节拍之前结算
        if (stunTimer > 0f)
        {
            stunTimer -= Time.deltaTime;
            stunElapsed += Time.deltaTime;
            if (stunTimer <= 0f)
            {
                stunTimer = 0f;
                // 【修死锁】眩晕结束就把阻挡标记清掉。
                //   旧逻辑只在"成功移动"时重置 blockHandled，但眩晕期间根本不移动 →
                //   永远成功不了 → blockHandled 永远 true → 下次再撞直接被 return，
                //   于是蛇顶着敌人永久静止 ✗
                blockHandled = false;
                RefreshAppearance();   // 眩晕结束：蛇头颜色恢复正常
                Debug.Log("眩晕结束，蛇恢复行动");
            }
        }

        // 2) 移动与表现（自由移动：每帧连续推进，没有"节拍"概念）
        UpdateFreeMovement(Time.deltaTime);

        // 4) 受击反馈：推进“被咬闪白”的计时（没有节点在闪时只做一次判断就返回，不产生额外开销）
        UpdateHitFlashes();
    }

    #endregion

    #region 自由移动（连续前进 + 轨迹采样身体）

    /// <summary>
    /// 自由移动的一帧：
    ///   ① 平滑转向输入 → 转向 → 前进（带碰撞检测）
    ///   ② 把新位置压进轨迹队列
    ///   ③ 按固定弧长在轨迹上采样出每一节身体的位置
    ///   ④ 把采样点反推成格子写回 node.gridPos（让敌人/炮塔/占位继续用格子）
    ///   ⑤ 更新每个模型的 position / rotation
    ///
    /// 【为什么不在这里用节拍】"蛇蛇大作战"手感的核心就是"连续、每帧微小移动"。
    ///   一旦按节拍跳格，转角就是 90° 硬折，长条模型必裂 ✗
    /// </summary>
    void UpdateFreeMovement(float dt)
    {
        // ---- 首次初始化：用当前头所在格心、以及"头朝第二节点"的方向起始 ----
        if (!freeMoveInitialized) InitFreeMovement();

        // ---- 生长：把预约的节真正长出来 ----
        //   【为什么放在这里】旧版生长是在 DoMove 里消费 growthPending 的，
        //   而自由移动不走 DoMove，不在这里消费就永远长不出来 ✗
        //   新节先挂在尾巴末端，随后由"轨迹采样"自然拉直到正确位置。
        if (growthPending > 0)
        {
            growthPending--;

            Vector3 tailPos = nodes.Count > 0 ? nodes[nodes.Count - 1].viewWorldPos : headWorld;
            // animate: true → 新节从极小缩放慢慢拉长，而不是"啪"地出现 ✓
            SnakeNode grown = CreateNode(grid.WorldToGrid(tailPos), animate: true);
            grown.viewWorldPos = tailPos;

            // 【没尾巴时，这一节直接长成尾巴】
            //   场景：尾巴被咬断后玩家花能量生长 → 新节补上尾巴，hasTail 恢复 ✓
            //   有尾巴时保持原逻辑：SyncNodeModels 会把最后一节重算成 Tail。
            if (!hasTail)
            {
                hasTail = true;
                // 【必须把 view 一起换成尾 prefab】
                //   只改 role 的话，SyncNodeModels 里 node.role==want 会判定"已是正确角色"直接跳过，
                //   于是 view 还是身段模型 → 长出来长得像身段、却被当成尾巴 ✗
                if (grown.view != null) Destroy(grown.view);
                grown.view = CreateView(grown.gridPos, SnakeNodeRole.Tail);
                grown.role = SnakeNodeRole.Tail;
                grown.baseScale = grown.view.transform.localScale;
                // 生长动画要重新起跑（新 view 的缩放刚被设成全尺寸）
                grown.growT = 0f;
            }

            SyncNodeModels();     // 角色重算
            RefreshAppearance();
        }

        // ---- ① 蛇头转向：坦克式角速度旋转 ----
        //
        // 【为什么改回"慢慢转头"】
        //   蛇自动前进、不能后退，所以只需要"往左/往右转"。
        //   按住 A/D 时蛇头以 headTurnSpeed（度/秒）持续旋转当前朝向，
        //   松手就保持方向直行 —— 这比"给一个目标方向再追过去"更像操控一条蛇 ✓
        //
        // 【为什么这样不会裂】
        //   转得慢 → 轨迹是一条平缓的弧 → 相邻节的切向差本来就小；
        //   身体由链式跟随瞬时贴住前一节，不做额外时间平滑 → 不滞后 ✓
        //   平滑只做在"蛇头路径"上（转速），这正是之前调通的那一套。
        // 【转向与前进解耦】眩晕/后退期间不前进，但**仍然允许转向**，
        //   这样玩家被撞后能立刻用 A/D 调整方向，等眩晕结束就朝新方向走 ✓
        //   （旧逻辑把两者绑在 canMove 上，眩晕时按键完全无反应，正是卡死感的一部分）
        // 【后退优先级更高】knockbackRemaining > 0 时禁止前进，
        //   否则撞地形时眩晕(0.2s) 比后退(0.25s) 先结束，会出现"同时前进+后退"互相抵消 ✗
        bool inputActive = (gameStarted || !waitForFirstInput) && !stationary;
        // 【甩尾期间原地不动】甩尾是"站定甩身体"的技能，边跑边甩会很怪，
        //   而且扇形判定以蛇头为圆心 —— 蛇头乱跑会让判定区域跟着漂移 ✗
        //   注意只禁"前进"，转向仍然允许（和眩晕的处理一致，操作手感更好）
        bool whipping = tailWhip != null && tailWhip.IsWhipActive;
        bool canMove = inputActive && !IsStunned && knockbackRemaining <= 0f && !whipping;

        if (moveDirSmooth.sqrMagnitude < 0.0001f) moveDirSmooth = Vector3.forward;

        // 输入平滑：键盘只有 -1/0/1 三档，指数平滑让"开始转/停止转"不生硬
        turnInput = Mathf.Lerp(turnInput, turnInputTarget,
                               1f - Mathf.Exp(-turnInputSmooth * dt));

        // 【被拉开 → 转向失效】
        //   贴墙转弯时头想转、身体被墙卡住 → 头身距离越拉越长 → 超过 maxBodyStretch 就露缝。
        //   所以：一旦超限就禁止转向，等身体跟上来（带恢复延迟防抖）再放行 ✓
        //
        // 【注意时序】bodyStretched 是**上一帧末尾**算出来的（见方法最后的 UpdateBodyStretch）。
        //   为什么不能在转向之前现算：那时 ChainFollowBodies 还没跑，
        //   读到的是上一帧的旧位置，等同于"用旧数据做旧决策" —— 而且晚一帧才生效 ✗
        //   上一帧末尾算好、本帧开头直接用，是唯一正确的时序 ✓
        bool turnLocked = bodyStretched;

        if (inputActive && !turnLocked && Mathf.Abs(turnInput) > 0.0001f)
        {
            // 绕 Y 轴旋转当前朝向：正角度 = 顺时针（右转），负 = 左转
            float delta = turnInput * headTurnSpeed * dt;
            moveDirSmooth = Quaternion.Euler(0f, delta, 0f) * moveDirSmooth;
            moveDirSmooth.y = 0f;
            moveDirSmooth.Normalize();
        }

        // ---- 【碰撞后退】在 knockbackDuration 内平滑后移，不是瞬移 ----
        //   只改 headWorld，身体由后面的链式跟随自然带上，整套视觉逻辑不用动 ✓
        if (knockbackRemaining > 0f)
        {
            float speed = knockbackDuration > 0.0001f
                ? knockbackDistance / knockbackDuration
                : knockbackDistance / 0.016f;
            float stepBack = Mathf.Min(knockbackRemaining, speed * dt);
            headWorld += knockbackDir * stepBack;
            knockbackRemaining -= stepBack;
        }

        // ---- 【冲刺计时】每帧递减，>0 时前进速度乘倍率 ----
        if (dashTimer > 0f) dashTimer = Mathf.Max(0f, dashTimer - dt);

        if (canMove)
        {
            // ---- ② 前进 + 碰撞检测 ----
            // 【为什么用世界坐标做判定，不查格子】
            //   斜向走时格子判定会在格线附近抖动（这帧算 A 格、下帧算 B 格）✗
            //   圆形/矩形距离检测是连续的，贴边滑行也顺滑 ✓
            //
            // 【冲刺】速度按曲线变化（升→峰→滑行），不是阶跃。
            //   只改"这一帧走多远"，不改 moveSpeed 字段本身 ——
            //   否则冲刺结束后要记得改回来，漏了就是永久超速 ✗
            float speedNow = moveSpeed * DashSpeedMultiplier();
            Vector3 step = moveDirSmooth * (speedNow * dt);
            Vector3 next = headWorld + step;

            if (CanMoveToWorld(next, out string reason, out float blockStun))
            {
                headWorld = next;
                blockHandled = false;
            }
            else
            {
                OnMoveBlocked(reason, blockStun);
            }
        }

        // ---- ③ 压入轨迹（链式方案下仍保留，用作回退与调试）----
        PushTrail(headWorld);

        // ---- ④ 身体定位 ----
        // 【链式瞬时跟随】每节严格保持与前一节 bodySpacing 的距离，
        //   前一节一动，本节这一帧立刻被拉到正确位置 —— 没有历史路径的"延迟" ✓
        ChainFollowBodies();

        // ---- ④.5 身体是否被拉超限 ----
        // 【为什么必须放在这】ChainFollowBodies 已经把所有节摆到本帧的最终位置，
        //   此刻量出来的节距才是真正会被玩家看到的那个值 ✓
        //   放在转向之前会读到上一帧的旧位置，等于晚一帧才响应，脱节已经发生了 ✗
        //   算完的 bodyStretched 会在**下一帧**的转向判断里用上（正确的时序）。
        UpdateBodyStretch(dt);

        // ---- ⑤ 摆放所有模型 ----
        ApplyNodeTransforms();
    }

    /// <summary>
    /// 创建冲刺风效物体（只建一次）。
    ///
    /// 【为什么是独立物体，不挂在蛇头节点下】
    ///   蛇头 prefab 的 localScale = (1.5, 1.3, 1.65)，而且本类每帧还会重写 localScale
    ///   （生长动画 × 血量缩放）。把 TrailRenderer / ParticleSystem 挂上去会：
    ///     · 拖尾宽度被父级 scale 放大 1.5~1.65 倍 → 参数失真
    ///     · 粒子在缩放后的空间里生成 → 位置错乱
    ///     · 每帧 localScale 变化持续干扰 → 渲染不稳定 ✗
    ///   独立物体（scale 恒为 1）由 SnakeDashVFX 自己每帧跟随蛇头位置，彻底隔离 ✓
    /// </summary>
    void EnsureDashVFX()
    {
        if (!useDashVFX || dashVFXObj != null) return;

        dashVFXObj = new GameObject("SnakeDashVFX");
        // 挂在场景根（不设父级）→ scale 天然是 1，不受蛇身缩放污染
        var vfx = dashVFXObj.AddComponent<SnakeDashVFX>();
        vfx.ApplyConfig(this, dashVFX);
    }

    /// <summary>首次进入自由移动：把蛇头放到"当前头格心"，朝向设为指向第二节点。</summary>
    void InitFreeMovement()
    {
        if (nodes.Count == 0) return;

        // 冲刺风效：建一个独立物体（不挂在蛇头下），只创建一次
        EnsureDashVFX();

        Vector3 headCenter = GridWorld(nodes[0].gridPos);
        headWorld = headCenter;

        // 【初始朝向：侧向，不要正对核心】
        //   出生点在核心正下方 spawnGap(=2) 格，距离 3×3 基地只有 1 格。
        //   如果朝 +Z（正对核心），自由移动下 0.4 秒就会撞上去 ✗
        //   所以取"垂直于 头→核心 方向"的侧向，让蛇开局贴着基地横向跑，
        //   玩家有充足空间熟悉转向 ✓
        Vector3 toCore = Vector3.forward;
        if (core != null)
        {
            Vector3 c = grid.GridToWorld(core.ResolveCoreGrid());
            Vector3 d = c - headCenter;
            d.y = 0f;
            if (d.sqrMagnitude > 0.0001f) toCore = d.normalized;
        }

        // Cross(up, toCore) 得到水平垂线
        Vector3 dir = Vector3.Cross(Vector3.up, toCore);
        if (dir.sqrMagnitude < 0.0001f) dir = Vector3.right;
        dir.Normalize();

        // 选"朝向地图中心那一侧"，避免开局就贴着地图边缘跑
        Vector3 mapCenter = grid.GridToWorld(new Vector2Int((grid.Width - 1) / 2, (grid.Height - 1) / 2));
        Vector3 towardCenter = mapCenter - headCenter;
        towardCenter.y = 0f;
        if (towardCenter.sqrMagnitude > 0.0001f && Vector3.Dot(dir, towardCenter) < 0f)
        {
            dir = -dir;
        }

        // 【初始移动方向】改用 moveDirSmooth（自由移动用的是方向向量，不再是角度）
        moveDirSmooth = dir;

        // 轨迹先铺满：从头部往"身后"按节距铺点，否则第一帧身体会挤在头上
        trail.Clear();
        float spacing = Mathf.Max(0.05f, bodySpacing);
        for (int i = 0; i < nodes.Count; i++)
        {
            Vector3 p = headWorld - dir * (i * spacing);
            trail.Add(p);

            // 【链式跟随也要初始化每节世界位置】
            //   ChainFollowBodies() 以"上一帧位置"为基础做距离约束，
            //   首帧必须先给个合理的初始值，否则所有节都堆在原点 ✗
            if (i < nodes.Count) nodes[i].viewWorldPos = p;
        }

        // 同步累计弧长：不这样做的话，裁剪逻辑会以为轨迹长度是 0，
        // 前期不会被裁、后期突然裁，身体长度会抖一下 ✗
        trailTotalLength = 0f;
        for (int i = 1; i < trail.Count; i++)
        {
            trailTotalLength += Vector3.Distance(trail[i - 1], trail[i]);
        }

        freeMoveInitialized = true;
    }

    /// <summary>把新头位置压到轨迹队首，并裁剪掉超出身体需要的尾巴。</summary>
    void PushTrail(Vector3 pos)
    {
        // 移动太小时不记点：避免轨迹点数暴涨（每帧都记会产生上千个点）
        if (trail.Count > 0 && (trail[0] - pos).sqrMagnitude < 0.000001f) return;

        if (trail.Count > 0) trailTotalLength += Vector3.Distance(trail[0], pos);
        trail.Insert(0, pos);

        // 需要保留的长度 = 身体总长 + 余量
        float needed = Mathf.Max(1, nodes.Count) * bodySpacing + trailMemory;

        // 从尾部裁剪：累计弧长超过 needed 就把最后一个点丢掉
        while (trail.Count > 2 && trailTotalLength > needed)
        {
            int last = trail.Count - 1;
            trailTotalLength -= Vector3.Distance(trail[last], trail[last - 1]);
            trail.RemoveAt(last);
        }
    }

    /// <summary>
    /// 【链式瞬时跟随】每节严格贴住前一节，由 bodyFollowSharpness 控制"贴得多紧"。
    ///
    /// 【为什么要有这个参数】
    ///   目标位置 = 前一节正后方 spacing 处（零间隙，不会断层）。
    ///   实际位置 = 从本节上一帧位置，按指数速度追向目标：
    ///     Lerp(旧, 目标, 1 - exp(-sharpness * dt))
    ///   · sharpness 拉满（默认 100）→ 几乎瞬时到位，身体零延迟、零间隙 ✓
    ///   · sharpness 小 → 身体会拖尾（软跟随）
    ///   这样"瞬时跟随"是一个**可以拉满的显式参数**，而不是写死的行为。
    ///
    /// 【为什么用"前一节正后方"而不是历史轨迹】
    ///   轨迹采样会让身体落在"蛇头过去某时刻的位置"上 → 转弯时像在追旧影子 ✗
    ///   直接以"前一节当前位置"为基准，前一节一动本节同帧就跟到位 ✓
    ///
    /// 【为什么不会断层】每节与前一节的距离恒为 spacing，且每帧重算，
    ///   不存在"这一节还在老地方"的滞后 → 头与身之间不会裂开 ✓
    /// </summary>
    void ChainFollowBodies()
    {
        if (nodes.Count == 0) return;

        // ===== 【驻守冻结跟随】（玩家要求）=====
        // 按住 Shift 时蛇头不再前进，但身体如果继续"跟随"，就会按链式规则
        // 被一节节拉直（因为头不动了，身体都朝头靠拢）→ 蛇身变成一条直线 ✗
        //
        // 【为什么直接 return 而不是改 blend】只要还调用 PlaceNode，身体位置就会被
        // 朝 target 拖动，哪怕 blend 很小也一样会慢慢变直 ✗
        // 彻底跳过 = 身体位置完全保持不变 → 能保持住弯曲的"S 形"姿态 ✓
        //
        // 【为什么头还是要摆】头固定在原地（stationary 时不前进），
        // 但 ApplyNodeTransforms 仍需要读 node.viewWorldPos 来摆模型，
        // 所以头的位置要在返回前写好。
        if (stationary && freezeBodiesWhileStationary)
        {
            PlaceNode(0, headWorld);
            return;   // 身体节位置一律不动
        }

        float spacing = Mathf.Max(0.05f, bodySpacing);
        // 拉满后 1-exp(-100*dt) ≈ 1（60fps 下 dt=0.016 → 0.998），等同瞬时
        float blend = 1f - Mathf.Exp(-bodyFollowSharpness * Time.deltaTime);

        // 头：直接用蛇头世界位置
        PlaceNode(0, headWorld);

        // 【核心滑动参数：循环外算一次】
        //   core.ResolveCoreGrid() 内部有 FindObjectOfType 兜底，
        //   放进每节循环里就是每帧几十次无谓查找 ✗
        Vector3 coreCenter = Vector3.zero;
        float coreHalf = 0f;
        bool slideCore = bodySlideOnCore && core != null;
        if (slideCore)
        {
            coreCenter = grid.GridToWorld(core.ResolveCoreGrid());
            coreHalf = core.BaseSize * grid.CellSize * 0.5f + bodyCoreRadius;
        }

        for (int i = 1; i < nodes.Count; i++)
        {
            Vector3 prev = nodes[i - 1].viewWorldPos;   // 前一节（本帧已摆好）

            // 【延伸方向】从"前前一节 → 前一节"，也就是**远离蛇头**的方向（后向）。
            //   身体要沿这个方向继续往后排，尾巴才会在正确的一端 ✓
            //
            // 【踩过的坑：尾巴跑到头那里】
            //   上一版写成 prevForward = nodes[i-1] - nodes[i-2]（后向），
            //   却又用 target = prev - prevForward * spacing（减去后向 = 朝头长回去）✗
            //   于是从 i=2 开始所有身体节都被算到前一节"更靠头"的一侧，
            //   整条蛇反向堆叠，尾巴模型出现在头部位置 —— 就是你看到的现象。
            //   正确：target = prev + 后向 * spacing，沿身体延伸方向继续排 ✓
            Vector3 back;
            if (i == 1)
            {
                // 第 1 节没有"前前一节"：蛇头的正后方 = 前进方向的反方向
                back = -moveDirSmooth;
            }
            else
            {
                back = nodes[i - 1].viewWorldPos - nodes[i - 2].viewWorldPos;
                back.y = 0f;
                if (back.sqrMagnitude < 0.000001f) back = -moveDirSmooth;
            }

            back.y = 0f;
            if (back.sqrMagnitude < 0.000001f) back = Vector3.back;

            // 目标 = 前一节位置 + 后向 × 间距（在身体末端继续往后长）
            Vector3 target = prev + back.normalized * spacing;

            // 从本节上一帧位置追向目标；sharpness 拉满 ≈ 直接等于目标
            Vector3 self = nodes[i].viewWorldPos;
            Vector3 pos = Vector3.Lerp(self, target, blend);

            // ---- 【核心滑动】只取消"朝核心"的位移分量，切向分量照常生效 ----
            //   这是本次的核心算法：把"自身 → 目标"这步位移拆成两个分量，
            //     · 朝核心方向（法向）：会往里钻就拿掉 ✓
            //     · 垂直于法向（切向）：保留，身体继续沿核心外墙滑动 ✓
            //   效果像"蛇身被墙挡住、顺着墙滑过去"，而不是停死或变形。
            if (slideCore && IsInsideCoreBox(pos, coreCenter, coreHalf))
            {
                Vector3 move = pos - self;          // 这一帧想走的位移
                move.y = 0f;

                if (move.sqrMagnitude > 0.0000001f)
                {
                    // 【法向 = 矩形最近表面的外法线】
                    //   为什么不直接用"终点 - 核心中心"：那个方向在核心深处会算歪
                    //   （比如靠近角上时，它指向角而不是最近的面），
                    //   推出来的分量会把身体往斜方向拽 ✗
                    //   用"最近的面"就永远垂直于墙，滑动手感正确 ✓
                    Vector3 normal = CoreSurfaceNormal(pos, coreCenter, coreHalf);

                    float into = Vector3.Dot(move, normal);
                    if (into < 0f)
                    {
                        // 把"朝里"的那部分减掉，只留切向分量
                        pos = self + (move - normal * into);
                    }
                }
            }

            // ---- 【硬约束：与前一节的距离必须等于 spacing】----
            // 【为什么必须加这一步】上一版只靠 Lerp 趋向 target：
            //   · blend(0.998) 不是 1，本来就留 0.2% 误差；
            //   · 沿墙滑动会进一步把 pos 挪离 target。
            //   两个偏差叠在一起，下一帧 self 就是偏的 → 误差逐节累积 →
            //   节距被撑到 1.5~2.0 倍，关节盖不住 → 就是玩家截图里的严重脱节 ✗
            //
            // 【为什么只改长度不改方向】方向由"跟随逻辑 + 滑动"共同决定（那是手感来源），
            //   只把长度拉回 spacing，节距永远精确、蛇身形状完全保留 ✓
            Vector3 link = pos - prev;
            link.y = 0f;
            float linkLen = link.magnitude;

            // 【阈值不能太小】如果 linkLen 只有 0.01，spacing/linkLen = 120，
            //   会把这一节弹到 120 倍远 → 节距瞬间爆炸 → 检测超限 → 一开局就冻结转向 ✗
            //   用 spacing * 0.01（正常值的 1%）当下限：小于它就说明两节几乎重合，
            //   直接沿 back 方向摆一个正常节距，不做除法缩放。
            if (linkLen > spacing * 0.01f)
            {
                pos = prev + link * (spacing / linkLen);
            }
            else
            {
                pos = prev + back.normalized * spacing;
            }

            PlaceNode(i, pos);
        }
    }

    /// <summary>点是否落在核心矩形（含 half 外扩）之内。</summary>
    static bool IsInsideCoreBox(Vector3 pos, Vector3 center, float half)
    {
        return Mathf.Abs(pos.x - center.x) < half && Mathf.Abs(pos.z - center.z) < half;
    }

    /// <summary>
    /// 取核心矩形上"离该点最近的那一面"的外法线（指向矩形外部）。
    ///
    /// 【为什么不用"点 − 核心中心"当法向】
    ///   那个方向在角落附近会指向**角**而不是最近的面，
    ///   拿它做投影会把身体往斜方向拽，滑动看起来是歪的 ✗
    ///   用最近面的法线就永远垂直于墙，贴着墙滑的手感正确 ✓
    ///
    /// 【怎么选最近面】比较"到左右两面的距离"与"到上下两面的距离"，
    ///   即比较 |dx| 与 |dz|：|dx| 更大 → 更靠近左右面。
    /// </summary>
    static Vector3 CoreSurfaceNormal(Vector3 pos, Vector3 center, float half)
    {
        float adx = Mathf.Abs(pos.x - center.x);
        float adz = Mathf.Abs(pos.z - center.z);

        if (adx >= adz)
        {
            float sign = (pos.x - center.x) >= 0f ? 1f : -1f;
            return new Vector3(sign, 0f, 0f);
        }
        else
        {
            float sign = (pos.z - center.z) >= 0f ? 1f : -1f;
            return new Vector3(0f, 0f, sign);
        }
    }

    /// <summary>
    /// 检测蛇身是否被拉得过开（任意相邻两节的间距超过 maxBodyStretch）。
    ///
    /// 【为什么用"最大节距"而不是"总长度"】脱节是**局部**现象：
    ///   只要有一对相邻节的间距超限，那一处就会露出缝隙。
    ///   总长度变大但每节间距正常 → 视觉上完全没问题 ✓
    ///
    /// 【为什么要带恢复延迟】贴墙转弯时，超限→禁止转向→身体跟上→恢复转向→立刻又超限，
    ///   会变成高频抖动。这里要求"连续 stretchRecoverDelay 秒都没超限"才真正放行 ✓
    ///
    /// 【性能】每帧遍历所有节做一次距离比较。30 节 = 30 次比较，可忽略。
    /// </summary>
    void UpdateBodyStretch(float dt)
    {
        if (!freezeTurnWhenStretched || nodes.Count < 2)
        {
            bodyStretched = false;
            return;
        }

        // 【上限值必须 > 正常节距，否则会永久冻结转向】
        //   踩过的坑：maxBodyStretch 被调成 0.8，而 bodySpacing = 1.2，
        //   硬约束让节距恒为 1.2 > 0.8 → 每帧都判定"超限" → 转向永久失效 ✗
        //   日志表现为：最大节距 1.200 / 上限 0.800 → bodyStretched=True 一直不动。
        //
        //   修法：把上限夹到"至少比正常节距大 5%"。
        //   为什么要 +5%：如果正好等于 bodySpacing，任何一丁点浮点误差都会判定超限，
        //   同样是永久冻结 ✗ 留 5% 余量才是安全的。
        //   【想限制得更紧？】那就调小 bodySpacing（缩短节距），而不是把上限压到节距以下。
        float minLimit = bodySpacing * 1.05f;
        float limit = Mathf.Max(minLimit, maxBodyStretch);

        // 如果玩家设的值低于安全下限，提示一次（帮他发现配错了）
        if (!stretchWarned && maxBodyStretch < minLimit)
        {
            stretchWarned = true;
            Debug.LogWarning($"[蛇身拉伸] maxBodyStretch={maxBodyStretch:F3} 小于安全下限 " +
                             $"{minLimit:F3}（= bodySpacing {bodySpacing:F3} × 1.05），" +
                             "已自动抬高，否则转向会永久冻结。建议把它调到 1.3~1.5。");
        }

        float limitSqr = limit * limit;

        bool over = false;
        for (int i = 1; i < nodes.Count; i++)
        {
            float dx = nodes[i].viewWorldPos.x - nodes[i - 1].viewWorldPos.x;
            float dz = nodes[i].viewWorldPos.z - nodes[i - 1].viewWorldPos.z;
            if (dx * dx + dz * dz > limitSqr) { over = true; break; }
        }

        if (over)
        {
            bodyStretched = true;
            stretchOkTimer = 0f;
        }
        else if (bodyStretched)
        {
            // 已经不超限了，但要连续稳住一段时间才解除
            stretchOkTimer += dt;
            if (stretchOkTimer >= stretchRecoverDelay) bodyStretched = false;
        }
    }

    /// <summary>
    /// 把一个节点的世界位置落到 node 上。
    ///
    /// 【为什么不再写 node.gridPos】
    ///   你要求"全部用世界坐标"，所以**世界坐标成为唯一真相**。
    ///   格子只作为"敌人寻路需要的离散查询结果"，由 Occupies() 现算，不再存状态 ✓
    ///   好处：蛇自己不再维护一份可能过期的格子数据，也就没有"判定属于哪个格子"的精度问题。
    ///
    /// 【为什么还保留 fromGridPos】
    ///   旧格子版 UpdateViews 会读它。虽然自由移动不走那条分支，
    ///   但留着同步（= 当前格）成本几乎为零，避免旧代码被误调用时拿到脏数据。
    /// </summary>
    void PlaceNode(int index, Vector3 worldPos)
    {
        SnakeNode node = nodes[index];
        node.viewWorldPos = worldPos;
        // 格子不主动维护了，但保留一个"大致所在格"给旧接口兜底（不参与任何判定）
        node.fromGridPos = node.gridPos;
    }

    /// <summary>
    /// 把所有节点的模型摆到采样位置，并按身体链算朝向。
    ///
    /// 【核心原则：整体慢 + 部位瞬时】（玩家反馈总结出的正确做法）
    ///   ① **整体慢**：蛇头用 headTurnSpeed 角速度缓慢转向 → 轨迹曲率小 → 各节切向差小
    ///   ② **部位瞬时**：身体各节的旋转**立即**对齐轨迹切线，不做任何时间平滑
    ///
    /// 【为什么身体不能做时间平滑】（上一版踩的坑）
    ///   上一版给每节都加了 Quaternion.Slerp 平滑旋转，结果是：
    ///   蛇头已经转完、身体还在慢慢追 → 节与节之间角度差被拉大 → **模型看着被拆开** ✗
    ///   平滑旋转不但没消除割裂，反而加剧了它。
    ///
    /// 【为什么现在不会裂】
    ///   蛇头转得慢，所以轨迹是一条**缓弧**；相邻采样点之间的切向差本来就很小。
    ///   每节直接对齐切线，角度差自然就小 → 段与段贴合 ✓
    ///   也就是说：**平滑应该做在"路径"上（蛇头转速），不是做在"每节朝向"上**。
    /// </summary>
    void ApplyNodeTransforms()
    {
        float dt = Time.deltaTime;

        // 【先同步炮台列表，再进循环】
        //   新建炮台那一帧如果放在循环末尾才补，它会在原点停一帧再跳到蛇身上 → 闪一下 ✗
        //   放在开头，新建的炮台在同一次循环里就会被摆到正确位置 ✓
        SyncTurretViews();

        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            if (node.view == null) continue;

            // ===== 【甩尾：整条身体绕蛇头弯成弧】=====
            // 【上一版错在哪】给每个节点的 rotation 叠加偏航角 —— 位置完全没动，
            //   结果每节都在原地扭一下 → 手风琴/锯齿状，非常丑 ✗
            // 【正确做法】改**位置**：把每个节点绕蛇头旋转一个角度，
            //   角度从蛇头到蛇尾**递增**（头 0°、尾最大），整条身体就弯成一条弧。
            //   位置弯了之后，"中心差分算朝向"会自动给出正确的弯曲朝向 ✓
            //   —— 这和"蛇转弯"时身体自然弯曲是同一个道理。
            // 具体公式统一在 DisplayPosOf 里，这里直接取（朝向和关节也用同一个函数）✓
            node.view.transform.position = DisplayPosOf(i);

            // ---- 统一缩放：生长动画 × 血量健康度 ----
            //   【为什么合并成一个计算】以前生长动画单独写 localScale；
            //     现在血量缩小也要写，两个各写各的会互相覆盖 ✗
            //     统一算出"目标系数"，再平滑靠近，一次写入 ✓
            //
            //   目标系数 = 生长系数 × 血量系数
            //     · 生长系数：新节从 growStartScale 长到 1
            //     · 血量系数：满血 = 1，血量见底 = minHpScale，中间线性插值
            //   头 / 身 / 尾 全走这套 → 整条蛇的受损状态一眼可见 ✓
            float growK = 1f;
            if (node.growT < 1f)
            {
                node.growT = (growAnimDuration > 0.0001f)
                    ? Mathf.Min(1f, node.growT + dt / growAnimDuration)
                    : 1f;
                // SmoothStep 让"长出来"有加速-减速，比线性更像生物生长
                growK = Mathf.Lerp(growStartScale, 1f, Mathf.SmoothStep(0f, 1f, node.growT));
            }

            float hpK = 1f;
            if (useHpShrink && node.maxHp > 0.0001f)
            {
                float hpRatio = Mathf.Clamp01(node.hp / node.maxHp);
                hpK = Mathf.Lerp(minHpScale, 1f, hpRatio);
            }

            float targetK = growK * hpK;

            // 指数平滑靠近目标：血量掉下去时"慢慢缩小"，而不是瞬间瘪掉 ✓
            // 但生长动画要跟得紧（否则新节会软趴趴），所以生长过程中直接对齐 growK
            float blend = 1f - Mathf.Exp(-hpShrinkSmooth * dt);
            node.displayScale = node.growT < 1f
                ? targetK
                : Mathf.Lerp(node.displayScale, targetK, blend);

            Vector3 s = node.baseScale;
            s.x *= node.displayScale;                         // 长轴：主要变化方向
            s.y *= node.displayScale;
            s.z *= node.displayScale;
            node.view.transform.localScale = s;

            // 【朝向：恢复到你调好 yaw=180/180 时用的中心差分算法】
            //   我这几轮把它改成单侧差分后，虽然 yaw 值没动，方向却变了 → 头尾朝向错乱。
            //   既然你说"朝向已经调好了"，这里就恢复原算法，保持那两个值不变 ✓
            //
            // 【甩尾时必须用"弯曲后的位置"算朝向】
            //   原来这里读 node.viewWorldPos（未弯曲的逻辑位置），
            //   而甩尾改的是 transform.position（弯曲后的显示位置）——
            //   两者不一致 → 身体弯了但每节朝向还是直的 → 看起来像"错位的直棍" ✗
            //   所以统一用一个辅助函数取"显示位置"：技能期间返回弯曲后的位置 ✓
            Vector3 dir;
            if (i == 0)
            {
                dir = (nodes.Count > 1)
                    ? DisplayPosOf(0) - DisplayPosOf(1)
                    : moveDirSmooth;
            }
            else if (i == nodes.Count - 1)
            {
                dir = DisplayPosOf(i - 1) - DisplayPosOf(i);   // 尾：朝前一节
            }
            else
            {
                dir = DisplayPosOf(i - 1) - DisplayPosOf(i + 1); // 中段：中心差分
            }

            dir.y = 0f;
            if (dir.sqrMagnitude < 0.000001f) continue;

            Quaternion look = Quaternion.LookRotation(dir.normalized, Vector3.up);

            float yaw = modelForwardOffset;
            if (node.role == SnakeNodeRole.Head) yaw += headYawOffset;
            else if (node.role == SnakeNodeRole.Tail) yaw += tailYawOffset;

            // 模型原始朝向沿 +X，LookRotation 让 +Z 指向 dir，所以先 -90° 把 +X 掰到 +Z
            // 【立即对齐，不做 Slerp】理由见方法注释：平滑要做在路径上，不是做在每节朝向上
            node.view.transform.rotation = look * Quaternion.Euler(0f, -90f + yaw, 0f);

            // ---- 【被撞摆头】只作用在蛇头模型、只在眩晕期间 ----
            //   【为什么只改最终 rotation，不改 moveDirSmooth】
            //     moveDirSmooth 是"真正的前进方向"，摆头纯属视觉表演，
            //     不能污染它，否则眩晕一结束蛇就朝歪的方向冲出去 ✗
            //   【为什么用正弦波】左右交替、幅度渐收，像"被撞得晃了一下"；
            //     用 stunElapsed 计时，眩晕结束自动归零（下一帧不再进入这个分支）。
            if (i == 0 && IsStunned && stunHeadWobbleDeg > 0f)
            {
                float wobble = Mathf.Sin(stunElapsed * stunHeadWobbleFreq * Mathf.PI * 2f)
                               * stunHeadWobbleDeg;
                node.view.transform.rotation *= Quaternion.Euler(0f, wobble, 0f);
            }

            // ---- 【甩尾的旋转已在上方"位置"里处理，这里不再叠加 rotation】----
            // 【为什么】上一版在这里给每节 rotation 加偏航角，位置没动 →
            //   每节原地扭一下，变成锯齿状 ✗
            //   现在改成"把位置绕蛇头转成弧"，朝向由下面的中心差分自动算出 ✓
            //   这样整条身体是**一条连续的弧**，和蛇转弯时的弯曲完全一样。

            // ---- 关节：本节(i) 与 下一节(i+1) 之间 ----
            // 【语义】joints[i] 连接节点 i 和 i+1，所以只有 i < Count-1 才有。
            //   这样 joints[0] 就是"蛇头与第一节"之间的关节 ✓（上一版缺的就是这个）
            if (i < nodes.Count - 1 && i < joints.Count && joints[i] != null)
            {
                // 【关节也必须用"显示位置"】否则蛇身弯成弧、关节却按直的逻辑位置摆放
                //   → 关节会和身体脱节，出现"管道飘在旁边" ✗
                Vector3 cur = DisplayPosOf(i);
                Vector3 next = DisplayPosOf(i + 1);
                Vector3 mid = (cur + next) * 0.5f;
                mid.y = jointHeight;   // 统一高度：美术调好的 0.13

                Transform jointTf = joints[i].transform;
                jointTf.position = mid;

                // 朝向：沿"本节 → 下一节"的连线，让管道顺着身体走向
                Vector3 jd = next - cur;
                jd.y = 0f;
                if (jd.sqrMagnitude > 0.000001f)
                {
                    Quaternion jl = Quaternion.LookRotation(jd.normalized, Vector3.up);
                    jointTf.rotation = jl * Quaternion.Euler(0f, jointYawOffset, 0f);
                }
            }

            // ---- 炮台：跟着本节位置走 ----
            // 【为什么在循环里做】炮台列表和 nodes 一一对应，
            //   位置刚在本帧算好（viewWorldPos），顺手摆最省事且一定是最新值 ✓
            if (i < turretViews.Count && turretViews[i] != null)
            {
                Transform tf = turretViews[i].transform;
                tf.position = node.viewWorldPos + Vector3.up * turretHeight;

                // 【朝向：优先瞄准敌人，没有目标才跟随蛇身】
                //   node.aimDir / hasAim 由 TurretSystem 每帧写入（它才知道射程内有没有敌人）。
                //   这里只负责"落地"—— 避免两个脚本同时改 transform.rotation 互相覆盖 ✗
                //
                // 【为什么要平滑】瞬间对准太生硬：敌人一进射程，炮口"啪"地跳过去 ✗
                //   用 RotateTowards（等角速度）按 turretAimTurnSpeed 转过去，
                //   稳定可预期，不会出现"追不上/来回抖"的问题 ✓
                //
                // 【为什么平滑做在"炮塔自己的旋转"上，而不是"瞄准方向"上】
                //   平滑瞄准方向会让炮口永远比敌人慢半拍（目标一直动 → 永远追不上）✗
                //   平滑最终旋转则只是"转得慢一点"，转到位后就完全对准了 ✓
                Quaternion targetRot;

                if (node.hasAim && node.aimDir.sqrMagnitude > 0.000001f)
                {
                    Vector3 a = node.aimDir;
                    a.y = 0f;
                    if (a.sqrMagnitude > 0.000001f)
                    {
                        // 模型默认朝向沿 +Z，LookRotation 正好让它指向瞄准方向
                        targetRot = Quaternion.LookRotation(a.normalized, Vector3.up)
                                    * Quaternion.Euler(0f, turretYawOffset, 0f);
                    }
                    else
                    {
                        targetRot = tf.rotation;   // 方向退化：保持不动
                    }
                }
                else
                {
                    // 没有目标：跟随蛇身朝向（炮口顺身体向前，看起来像"收枪待命"）
                    targetRot = node.view.transform.rotation
                                * Quaternion.Euler(0f, turretYawOffset, 0f);
                }

                if (turretAimTurnSpeed > 0.001f)
                {
                    // 等角速度转向：每帧最多转 turretAimTurnSpeed*dt 度
                    tf.rotation = Quaternion.RotateTowards(
                        tf.rotation, targetRot, turretAimTurnSpeed * dt);
                }
                else
                {
                    // 参数配成 0：退回瞬间对准（老行为，方便对比）
                    tf.rotation = targetRot;
                }
            }
        }
    }

    /// <summary>
    /// 取第 index 节"实际显示位置"。
    ///
    /// 【为什么需要这个函数】
    ///   平时显示位置 == 逻辑位置（node.viewWorldPos）。
    ///   但**甩尾技能期间**，整条身体被"绕蛇头旋转"弯成了弧，
    ///   显示位置就不再等于逻辑位置了。
    ///
    ///   而"朝向"和"关节位置"都必须基于**显示位置**计算：
    ///     · 朝向用逻辑位置 → 身体弯了但每节还是直的 → 像错位的直棍 ✗
    ///     · 关节用逻辑位置 → 关节飘在身体外面 ✗
    ///   所以统一走这个函数，保证三处（位置/朝向/关节）用的是同一套坐标 ✓
    ///
    /// 【旋转公式】把第 i 节绕蛇头转 (i × perNode) 度：
    ///   角度沿身体线性递增 → 整条身体弯成一条平滑的弧，
    ///   和"蛇转弯"时身体自然弯曲的形状完全一样 ✓
    /// </summary>
    Vector3 DisplayPosOf(int index)
    {
        if (index < 0 || index >= nodes.Count) return Vector3.zero;

        Vector3 pos = nodes[index].viewWorldPos;

        // 不在甩尾状态：显示位置就是逻辑位置（零开销快速返回）
        if (tailWhip == null || !tailWhip.IsWhipActive) return pos;
        if (nodes.Count == 0) return pos;

        Vector3 pivot = nodes[0].viewWorldPos;   // 绕蛇头转
        float angle = tailWhip.CurrentYawOffset * index;
        if (Mathf.Abs(angle) < 0.001f) return pos;

        Vector3 offset = pos - pivot;
        offset = Quaternion.Euler(0f, angle, 0f) * offset;   // 俯视平面内弯曲
        return pivot + offset;
    }

    /// <summary>
    /// 自由移动下的碰撞判定：**全部用世界坐标**，不再查格子。
    ///
    /// 【为什么不再用格子】
    ///   斜向移动时，格子判定会在格线附近抖动（这一帧算 A 格、下一帧算 B 格），
    ///   于是"贴着墙走"会一卡一卡、自碰撞忽有忽无 ✗
    ///   改成圆形/矩形距离检测后，判定是连续的，贴边滑行也顺滑 ✓
    ///
    /// 【四种阻挡】
    ///   · 地图边界：头位置 + 半径是否超出地图范围
    ///   · 核心基地：头位置 + 半径 是否侵入基地矩形
    ///   · 自己身体：与身后第 skip 节之外的节点做圆-圆距离检测
    ///   · 敌人：与所有敌人的世界位置做距离检测
    /// </summary>
    bool CanMoveToWorld(Vector3 pos, out string reason, out float stun)
    {
        reason = null;
        stun = 0f;

        float r = headRadius;

        // ---- ① 地图边界 ----
        // 地图范围是 ±(Width*cellSize/2)，但蛇头有半径，要往里收 r
        float halfW = grid.Width * grid.CellSize * 0.5f - r;
        float halfZ = grid.Height * grid.CellSize * 0.5f - r;
        if (Mathf.Abs(pos.x) > halfW || Mathf.Abs(pos.z) > halfZ)
        {
            reason = "地图边界";
            stun = terrainStunDuration;
            return false;
        }

        // ---- ② 核心基地（3×3 矩形 + 蛇头半径）----
        if (core != null)
        {
            Vector3 coreCenter = grid.GridToWorld(core.ResolveCoreGrid());
            float half = core.BaseSize * grid.CellSize * 0.5f + r;
            if (Mathf.Abs(pos.x - coreCenter.x) < half && Mathf.Abs(pos.z - coreCenter.z) < half)
            {
                reason = "核心";
                stun = terrainStunDuration;
                return false;
            }
        }

        // ---- ③ 自己身体：圆-圆距离 ----
        // 跳过身后 selfCollisionSkip 节：自由移动时头紧贴自己身体转弯，
        //   不豁免会立刻判"撞自己" ✗
        int skip = Mathf.Clamp(selfCollisionSkip, 0, Mathf.Max(0, nodes.Count - 1));
        float selfDist = r * 2f;   // 两节相撞的临界距离 ≈ 两个半径
        float selfSqr = selfDist * selfDist;
        for (int i = skip + 1; i < nodes.Count; i++)
        {
            Vector3 p = nodes[i].viewWorldPos;
            float dx = p.x - pos.x;
            float dz = p.z - pos.z;
            if (dx * dx + dz * dz < selfSqr)
            {
                reason = "自己的身体";
                stun = terrainStunDuration;
                return false;
            }
        }

        // ---- ④ 敌人 ----
        // 【冲刺撞击：不后退，改为咬伤敌人】（玩家要求）
        //   冲刺时蛇头撞到敌人 → 不触发眩晕/后退，而是对敌人造成伤害 + 播特效，
        //   并且**允许蛇继续前进**（穿过这只敌人），这样才有"冲过去咬一口"的感觉 ✓
        //   非冲刺状态下保持原逻辑：撞到敌人 → 眩晕 + 后退 ✗
        if (IsDashing)
        {
            // 找出这一帧撞到的所有敌人（可能一次撞到 2~3 只）
            EnemyAI.FindEnemiesNear(pos, r + enemyRadius, dashHitBuffer);

            if (dashHitBuffer.Count > 0)
            {
                bool hitSomething = false;

                for (int i = 0; i < dashHitBuffer.Count; i++)
                {
                    EnemyAI e = dashHitBuffer[i];
                    if (e == null || e.IsDead) continue;

                    // ===== 【关键：同一次冲刺里，每只敌人只咬一次】=====
                    // 【为什么必须去重】冲刺持续 0.6 秒 ≈ 36 帧，而 CanMoveToWorld 每帧都会调。
                    //   如果不去重，同一只敌人会被连续咬 36 次 → 3×36 = 108 伤害 → 一碰就死 ✗
                    //   这正是"敌人一撞就死"的根因。
                    //
                    // 【为什么用"已咬过的敌人集合"而不是时间冷却】
                    //   时间冷却会遇到"冷却刚好结束、蛇还没走开 → 又咬一次"的边界问题；
                    //   用集合就非常明确：这次冲刺内咬过的，直接跳过 ✓
                    //   冲刺结束时清空集合（见 RequestDash），下一次冲刺可以重新咬。
                    if (dashHitEnemies.Contains(e)) continue;

                    dashHitEnemies.Add(e);
                    hitSomething = true;

                    // 【为什么用 TakeDamage】它内部已经处理了：
                    //   · 扣血 → 死亡还给对象池
                    //   · 没死 → 调 FlashOnHit() 闪红 ✓（玩家要的"受击闪红"免费得到）
                    e.TakeDamage(dashDamage);

                    // 在撞击位置炸一小团粒子（暖橙红，像咬出血花）
                    VFXBurst.Play(e.transform.position + Vector3.up * 0.35f,
                                  dashHitColor, dashHitParticles);
                }

                if (hitSomething) AudioManager.Instance?.PlayHit();   // 咬中的反馈音
                dashHitBuffer.Clear();
            }

            // 【关键】冲刺时即使撞到敌人也返回 true → 蛇头继续前进，不后退不眩晕 ✓
            return true;
        }

        if (EnemyAI.IsAnyEnemyNear(pos, r + enemyRadius))
        {
            reason = "敌人";
            stun = enemyStunDuration;
            return false;
        }

        return true;
    }

    #endregion

    #region 输入与输入缓冲

    /// <summary>读取这一帧的转向输入（坦克式 A/D）。</summary>
    void ReadInput()
    {
        // 【为什么只用 A/D】蛇是自动前进、不能后退的，W/S 没有意义 ✗
        //   A = 持续左转，D = 持续右转，都不按 = 直行。
        //   蛇头以 headTurnSpeed（度/秒）慢慢转，身体瞬时跟随 → 既跟手又不会把模型扯裂 ✓
        // 【为什么用 GetKey】按住要持续转，不是按一下转一点。
        float target = 0f;
        if (Input.GetKey(KeyCode.A) || Input.GetKey(KeyCode.LeftArrow)) target -= 1f;
        if (Input.GetKey(KeyCode.D) || Input.GetKey(KeyCode.RightArrow)) target += 1f;
        turnInputTarget = target;

        // 第一次按方向键：游戏启动（避免开局蛇自己乱窜）
        if (!gameStarted && Mathf.Abs(target) > 0.01f) gameStarted = true;
    }

    /// <summary>
    /// 读取生长输入（DEV-001）：点按 Space 尝试花能量预约生长 1 节。
    /// 用 GetKeyDown（“按下”的那一帧）而不是 GetKey：按住 Space 不放不应该连续扣能量，
    /// 一次按下 = 一次购买意图，符合“点按”的策划描述。
    /// 注意：按 Space 不会启动游戏节拍（gameStarted 仍只由方向键触发），
    /// 这样玩家可以在开局先攒能量、先预约生长，而不会一按 Space 蛇就自己往前窜。
    /// </summary>
    void ReadGrowInput()
    {
        if (Input.GetKeyDown(KeyCode.Space)) RequestGrow();
        if (Input.GetKeyDown(KeyCode.W)) RequestDash();
    }

    /// <summary>
    /// 当前冲刺速度倍率（1.0 = 正常速度）。冲刺中随时间走一条"升—峰—降"的曲线。
    ///
    /// 【曲线设计】
    ///   进度 p = 已过时间 / 总时长（0 → 1）
    ///   · p &lt; rise：线性升 1.0 → 峰值（加速段，占 rise 比例）
    ///   · p ≥ rise：缓出（ease-out）从峰值降回 1.0（滑行段）
    ///
    /// 【为什么衰减用"缓出"而不是线性】
    ///   线性会让速度"匀速掉线"，感觉像有人在往回拽；
    ///   缓出（1-(1-t)²）是"一开始掉得快、后面越来越慢"，
    ///   更像物理上的惯性滑行 —— 冲出去之后靠"余速"往前飘 ✓
    ///
    /// 【为什么加速段用线性】
    ///   加速要"干脆"，线性最直接；用曲线会让起步发软，失去冲刺的爆发感。
    /// </summary>
    float DashSpeedMultiplier()
    {
        if (dashTimer <= 0f || dashTotal <= 0.0001f) return 1f;

        // p: 0（刚按下）→ 1（冲刺结束）
        float p = Mathf.Clamp01((dashTotal - dashTimer) / dashTotal);

        float rise = Mathf.Clamp(dashRiseRatio, 0.05f, 0.95f);

        if (p < rise)
        {
            // 加速段：线性 1.0 → 峰值
            float t = p / rise;
            return Mathf.Lerp(1f, dashSpeedMultiplier, t);
        }
        else
        {
            // 滑行段：峰值 → 1.0，缓出
            float t = (p - rise) / (1f - rise);     // 0 → 1
            float eased = 1f - (1f - t) * (1f - t); // ease-out（先快后慢）
            return Mathf.Lerp(dashSpeedMultiplier, 1f, eased);
        }
    }

    /// <summary>
    /// 冲刺：消耗能量，短时间内让蛇加速前进。
    ///
    /// 【为什么用 GetKeyDown】一次按下 = 一次购买，按住不放不该连续扣能量。
    /// 【为什么先扣费再生效】和 RequestGrow 一致：TrySpend 失败就什么都不改，
    ///   保证能量不足时按键完全无效果，不会出现"免费冲刺"的漏洞 ✓
    /// 【为什么要判断已经在冲刺】冲刺中再按一次不该重复扣能量（玩家会连按）。
    /// </summary>
    public void RequestDash()
    {
        if (energy == null) return;

        // 正在冲刺：忽略（避免连按重复扣费）
        if (dashTimer > 0f) return;

        int cost = Mathf.Max(1, dashCost);
        if (!energy.TrySpend(cost))
        {
            AudioManager.Instance?.PlayError();
            Debug.Log($"能量不足，无法冲刺（需要 {cost}，当前 {energy.DefenseEnergy}）");
            return;
        }

        dashTotal = Mathf.Max(0.05f, dashDuration);
        dashTimer = dashTotal;

        // 【清空"已咬过的敌人"记录】新一次冲刺，每只敌人可以重新被咬一口。
        //   不去清的话，上局咬过的敌人这一局就再也咬不到了 ✗
        dashHitEnemies.Clear();

        AudioManager.Instance?.PlayDash();   // 冲刺音（推进器点火，pitch 拉高压短）
        Debug.Log($"冲刺！峰值 ×{dashSpeedMultiplier}，持续 {dashTotal:0.0} 秒");
    }

    /// <summary>
    /// 刷新驻守状态（DEV-002）：按住左 Shift 或右 Shift 都算驻守。
    /// 用 GetKey（持续按住为 true）而不是 GetKeyDown：驻守是一个持续“状态”，不是一次性动作。
    /// 每帧只在这里读一次输入并缓存成 stationary，炮塔等其他系统读 IsStationary 属性即可，
    /// 不需要各自去轮询键盘（分散读输入会让以后换手柄/触屏时要改很多地方）。
    /// 左右 Shift 都认：左手在 WASD 上时，右手按右 Shift 更顺手。
    /// </summary>
    void ReadStationaryInput()
    {
        stationary = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
    }

    /// <summary>
    /// 读取炮塔编辑输入（DEV-003）——**【一次 E 只换一次点击】**：
    ///   E 键     —— 进入 / 取消“待命”状态（再按一次 E 可主动取消）；
    ///   鼠标左键 —— 待命期间点一下：点中可升级的蛇身中段就建造，**无论成败都立即退出待命**。
    ///
    /// 为什么改成“一次一换”：原来按一次 E 就一直挂在编辑模式里，玩家随手一次左键就会花掉能量，
    /// 而建造是有成本的（默认 3 能量）。一次一换意味着**每次花钱都要一次明确的操作意图**。
    /// 待命期间还会做“悬停高亮”（见 UpdateHover），让玩家点之前就看清会建在哪一节。
    ///
    /// 取点方式：从摄像机往鼠标位置发一条射线，与 y=0 的地面平面求交得到世界坐标，
    /// 再找“离这个点最近的那个方块”（见 FindNearestNodeIndex）。
    ///
    /// 【为什么不能“先算格子、再按 gridPos 找节点”—— 这里踩过坑】
    ///   方块是在两格之间平滑滑行的（见 UpdateViews）：任何时刻它的“逻辑格”其实已经走到下一格了，
    ///   而玩家看到的还在半路上。若先 WorldToGrid 求出格子、再按 gridPos 匹配，
    ///   命中的会是“视觉上还落在这一格”的那个节点 —— 也就是你点的那一节的**后一节**，
    ///   现象就是“点这个方块，变成炮塔的却是后面那个”。所以输入拾取必须用“看到的位置”。
    ///
    /// 用数学平面求交而不是物理射线检测：不依赖地面必须有 Collider（Plane 上的 MeshCollider
    /// 一旦被删/被改就失效），也少一次物理查询。地面就是 y=0（GridManager.GridToWorld 的 y 恒为 0）。
    /// 注意：以后接 UI（DEV-007）时要在这里加 EventSystem.current.IsPointerOverGameObject()
    /// 判断，否则点 UI 按钮会顺带在场景里造炮塔。
    /// </summary>
    void ReadTurretInput()
    {
        // 【V5：E 键已移除】
        //   现在只能用屏幕底部的炮塔卡片进入待命（见 TurretCardBar）。
        //   为什么去掉键盘入口：两套入口会让"当前到底在不在待命"变得难以理解，
        //   而且卡片已经可视化显示价格和可用状态，比记快捷键更友好。

        if (!turretEditMode)
        {
            ClearHover();   // 没在待命：确保高亮被清掉（比如刚被一次点击消费掉）
            return;
        }

        UpdateHover();      // 每帧更新“鼠标指着哪一节”（只在真的换了目标时才重画颜色）

        if (!Input.GetMouseButtonDown(0)) return;

        // 点 UI 上时不要顺带在场景里建造。
        // IsPointerOverGameObject 判断"鼠标是不是在某个 UI 元素上"——
        // 没有这个判断的话，点底部卡片的同时也会触发"点场景建造"✗
        if (UnityEngine.EventSystems.EventSystem.current != null &&
            UnityEngine.EventSystems.EventSystem.current.IsPointerOverGameObject())
        {
            return;
        }

        // 一次待命只换一次点击：点完立刻退出待命，无论有没有真的建成
        bool built = TryBuildTurretAtMouse();
        SetTurretEditMode(false, built);

        // 【修复"建造炮塔瞬间会开火"】（玩家反馈）
        //   点击蛇身建造的那一帧，鼠标还按着；炮塔已建好 →
        //   下一帧 TurretSystem 就会把"按住左键"当成开火指令，打出一发 ✗
        //   这里通知炮塔系统：屏蔽开火，直到玩家松开鼠标 ✓
        if (turretSystem == null) turretSystem = FindObjectOfType<TurretSystem>();
        if (turretSystem != null) turretSystem.SuppressFireUntilMouseUp();
    }

    // 缓存炮塔系统引用（TurretSystem 在场景里可能后于本组件存在）
    TurretSystem turretSystem;

    /// <summary>
    /// 待命期间每帧更新悬停目标：只有“现在真能建造”的节点才高亮
    /// （是蛇身中段、不是已有炮塔、且能量够）——玩家不用先点一次试错，就能看出该点哪里、能量够不够。
    /// 只在指针真的换了目标时才重画颜色，避免每帧写 MaterialPropertyBlock。
    /// </summary>
    void UpdateHover()
    {
        int index = -1;

        if (TryGetMouseGroundPoint(out Vector3 world))
        {
            int candidate = FindNearestNodeIndex(world);
            if (CanUpgradeToTurret(candidate)) index = candidate;
        }

        if (index == hoverNodeIndex) return; // 目标没变：不必重画

        hoverNodeIndex = index;
        RefreshAppearance();
    }

    /// <summary>清掉悬停高亮（退出待命时调用）。</summary>
    void ClearHover()
    {
        if (hoverNodeIndex < 0) return;

        hoverNodeIndex = -1;
        RefreshAppearance();
    }

    /// <summary>鼠标射线与 y=0 地面求交；成功时通过 out 返回交点世界坐标。</summary>
    bool TryGetMouseGroundPoint(out Vector3 world)
    {
        world = default;

        Camera cam = Camera.main;
        if (cam == null) return false;

        var ground = new Plane(Vector3.up, Vector3.zero); // 地面：y=0 的水平面
        Ray ray = cam.ScreenPointToRay(Input.mousePosition);
        if (!ground.Raycast(ray, out float enter)) return false; // 射线与地面平行或朝上：没点到地面

        world = ray.GetPoint(enter);
        return true;
    }

    /// <summary>把“这一次左键”翻译成一次建造尝试；返回是否真的建成了。</summary>
    bool TryBuildTurretAtMouse()
    {
        if (!TryGetMouseGroundPoint(out Vector3 world)) return false;

        int index = FindNearestNodeIndex(world);
        if (index < 0) return false; // 没点中任何方块（或离得太远）：不扣能量

        return TryUpgradeNodeToTurret(index);
    }

    /// <summary>
    /// 把一个方向加入缓冲队列。
    /// 关键：合法性要相对“队列里最后一个方向”判断，而不是当前 moveDir，
    /// 这样快速连转（如 上->左->下）时每一步都按“当时的朝向”校验，才不会误判。
    /// </summary>
    void BufferDirection(Vector2Int dir)
    {
        Vector2Int refDir = buffer.Count > 0 ? buffer[buffer.Count - 1].dir : moveDir;

        if (dir == refDir) return;  // 和最后方向相同：无意义，忽略
        if (dir == -refDir) return; // 直接 180° 反向会撞到自己，拒绝（贪吃蛇基本规则）

        if (buffer.Count >= maxBuffer) buffer.RemoveAt(0); // 队列满：丢掉最老的，保留玩家最新意图
        buffer.Add(new BufferedInput { dir = dir, time = Time.time });
    }

    #endregion

    #region 逻辑移动（每个节拍执行一次）

    /// <summary>
    /// 统一处理“蛇头没能进入目标格”。不管撞的是地形还是敌人，都走这一个入口：
    ///   1) 本拍一定不移动（调用方在调用后立即 return，不会执行 DoMove）；
    ///   2) 触发眩晕：眩晕时长 &gt; 0 时进入眩晕（节拍完全不推进 + 蛇头变警示色 + HUD 显示原因）；
    ///      时长 = 0 时只挡住这一拍（旧行为）；
    ///   3) 同一处阻挡只处理一次：用已有的 blockHandled 闸门去重，避免顶着墙不放时反复眩晕/刷日志。
    /// 统一的意义：撞墙 / 撞自己 / 撞核心 / 撞敌人 四种情况共用同一套状态与反馈，
    /// 不会再出现“某种碰撞忘了加提示”“某种碰撞没有反馈”这类不一致。
    /// reason：给玩家看的原因文案（"地图边界" / "核心" / "自己的身体" / "敌人"）。
    /// duration：这次阻挡要眩晕多久（秒），由 CanMoveTo 按原因取出对应配置。
    /// </summary>
    void OnMoveBlocked(string reason, float duration)
    {
        LastBlockReason = reason; // 先记下原因：HUD 用它显示“晕在了什么东西上”，音效/震屏以后也能按原因区分

        // 同一处阻挡只处理一次：玩家按住方向键顶着墙或敌人不放时，
        // 不要每隔一个节拍就重新眩晕 + 刷一条日志（那种“反复被罚”的手感很糟，日志也会刷屏）。
        // blockHandled 会在“成功移动”或“眩晕结束”时重置（见下），所以下一次碰撞仍会正常触发。
        if (blockHandled) return;
        blockHandled = true;

        if (duration <= 0f)
        {
            Debug.Log($"前方被阻挡（{reason}），等待转向"); // 兼容“把眩晕时长配成 0”的调参情况
            return;
        }

        stunTimer = duration;
        stunElapsed = 0f;

        // ---- 【撞了就后退】这是防卡死的核心 ----
        //   蛇自动前进，只"停住"会一直贴着障碍；后退一段才腾出转向空间 ✓
        //   方向取撞击瞬间的反方向，存到 knockbackDir，
        //   由 UpdateFreeMovement 在 knockbackDuration 内平滑走完（不是瞬移）。
        knockbackDir = -moveDirSmooth;
        knockbackDir.y = 0f;
        if (knockbackDir.sqrMagnitude < 0.0001f) knockbackDir = Vector3.back;
        knockbackDir.Normalize();
        knockbackRemaining = Mathf.Max(0f, knockbackDistance);

        RefreshAppearance(); // 立刻换成眩晕色：让玩家明白不是“按键没反应”，而是撞到了东西
        AudioManager.Instance?.PlayStun(); // 撞到东西的闷响：声音比颜色更快让人反应过来
        Debug.Log($"撞上{reason}：眩晕 {duration:0.0} 秒，后退 {knockbackDistance:0.#} 米");
    }

    /// <summary>删除缓冲队列里所有超过 inputLifetime 还没执行的旧指令。</summary>
    void PurgeExpired()
    {
        while (buffer.Count > 0 && Time.time - buffer[0].time > inputLifetime)
        {
            buffer.RemoveAt(0);
        }
    }

    /// <summary>
    /// 判断蛇头能否进入格子 p；不能进入时用 out 参数给出“原因”和“该原因对应的眩晕时长”。
    /// 把“能不能走”和“为什么不能走”合并成一次查询：
    ///   TryStep 里就不必为每种阻挡各写一遍 if，以后要加新阻挡类型（比如陷阱格）也只改这一处。
    /// 敌人也算阻挡（见 EnemyAI.IsAnyEnemyAt）——蛇身是城墙，不能从敌人身上穿过去。
    /// </summary>
    bool CanMoveTo(Vector2Int p, out string reason, out float stunDuration)
    {
        reason = null;
        stunDuration = 0f;

        if (!grid.IsInside(p))
        {
            reason = "地图边界";
            stunDuration = terrainStunDuration;
            return false;
        }

        // 核心基地（3×3 = 9 格）都不能踩：蛇撞上去要受伤/眩晕
        if (core != null && core.IsCoreCell(p))
        {
            reason = "核心";
            stunDuration = terrainStunDuration;
            return false;
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].gridPos == p)
            {
                reason = "自己的身体";
                stunDuration = terrainStunDuration;
                return false;
            }
        }

        if (EnemyAI.IsAnyEnemyAt(p))
        {
            reason = "敌人";
            stunDuration = enemyStunDuration;
            return false;
        }

        return true; // 可以进入
    }

    #endregion

    #region 表现层（3D 平滑，纯视觉，不影响玩法）

    // 复用的位置缓冲：每帧重写，不产生 GC（List<T> 只在节点数变化时扩容）
    readonly List<Vector3> rawPos = new List<Vector3>();
    void EnsureRawPosBuffer(int n)
    {
        while (rawPos.Count < n) rawPos.Add(Vector3.zero);
        // 不主动 RemoveRange：节点变少时多出来的槽位不会被读到，下次变多直接复用 ✓
    }

    /// <summary>按蛇身链给每个模型算朝向（仅模型版调用）。</summary>
    void UpdateModelRotations()
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            if (node.view == null) continue;

            // 【中心差分算朝向】用"前一节 → 后一节"的方向，而不是"自己 → 前一节" ✗
            //   为什么：直角转弯时，若用相邻两节方向，中间节会硬折 90°；
            //   用前后两节的中点方向，等于给折线做了一次"切线平均"，
            //   直角被摊成两个 45°，视觉上就是圆滑过渡 ✓
            //   这是让分节模型看起来连贯的关键技巧。
            Vector3 dir;
            Vector3 mine = node.view.transform.position;

            if (i == 0)
            {
                // 头：朝前一节（i=1）的方向；只有 1 节时用本拍移动方向兜底
                if (nodes.Count > 1)
                {
                    dir = nodes[0].view.transform.position - nodes[1].view.transform.position;
                }
                else
                {
                    dir = grid.GridToWorld(node.gridPos) - grid.GridToWorld(node.fromGridPos);
                }
            }
            else if (i == nodes.Count - 1)
            {
                // 尾：朝前一节（更靠头）
                dir = nodes[i - 1].view.transform.position - mine;
            }
            else
            {
                // 中段：中心差分（前一节 − 后一节）
                dir = nodes[i - 1].view.transform.position - nodes[i + 1].view.transform.position;
            }

            dir.y = 0f;
            if (dir.sqrMagnitude < 0.0001f) continue;   // 原地不动：保留上一帧朝向

            Quaternion look = Quaternion.LookRotation(dir.normalized, Vector3.up);

            // 模型原始朝向沿 +X，Quaternion.LookRotation 默认让 +Z 指向 dir，
            //   所以先转 -90°(Y) 把 +X 掰到 +Z，再叠加各角色偏移供美术微调 ✓
            float yaw = modelForwardOffset;
            if (node.role == SnakeNodeRole.Head) yaw += headYawOffset;
            else if (node.role == SnakeNodeRole.Tail) yaw += tailYawOffset;

            Quaternion fix = Quaternion.Euler(0f, -90f + yaw, 0f);

            // 【立即跟随，不做 Slerp 平滑】
            //
            //   【为什么去掉 Slerp】（上一版踩的坑）
            //     之前用 Quaternion.Slerp 让朝向"慢慢转过去"，还把速度调慢求柔和，
            //     结果蛇身、蛇尾**滞后于蛇头** —— 头已经转完了，后面还在慢慢追 ✗
            //     玩家要的是"头一转，全身立刻跟上"，不是拖泥带水。
            //
            //   【那平滑从哪来？】来自"空间"，不是"时间"：
            //     · 每节位置由 ChainFollowBodies 连续跟随（不是按格跳）
            //     · 朝向用中心差分（前一节 − 后一节），算出的方向随位置连续变化
            //     · 蛇头用 headTurnSpeed 慢转 → 轨迹是平缓的弧，不是直角折线
            //   三者都是**当帧即时生效**的几何圆角，所以既圆滑、又零延迟 ✓
            //   再叠 Slerp 只会引入时间滞后，是多余且有害的 ✗
            node.view.transform.rotation = look * fix;
        }
    }

    /// <summary>
    /// 格子 -> 世界位置，并把物体抬高使其"坐"在地面上。
    /// 【模型版为什么单独一个高度】旧 Cube 用 nodeScale*0.5 正好半身位；
    ///   平口模型的 prefab 尺寸是美术调好的（约 1 格），再用 0.8*0.5 会略低。
    ///   给个独立参数，方便在 Inspector 里微调，不用改模型 ✓
    /// </summary>
    float ViewHeight => useModelNodes ? modelViewHeight : nodeScale * 0.5f;
    Vector3 GridWorld(Vector2Int p) => grid.GridToWorld(p) + Vector3.up * ViewHeight;

    /// <summary>
    /// 按“角色 + 状态”刷新每个方块的颜色。
    /// 分两层算色，写得越靠后优先级越高：
    ///   1) 角色层：头=绿 / 尾=尾巴色 / 炮塔=金 / 普通身体=青；
    ///   2) 状态层：眩晕（头变警示色）＞ 刚被咬（整节闪白）＞ 血量受损（越少越偏向受损色）。
    /// 用 MaterialPropertyBlock 改色，而不是 renderer.material = new Material：
    /// 直接访问 .material 会偷偷复制一份材质实例，既浪费内存、破坏 SRP Batcher
    /// 合批，又可能产生 GC；PropertyBlock 可以在共享同一材质的同时，
    /// 只覆盖这一个物体的颜色参数，是改单个物体颜色的推荐做法。
    /// </summary>
    void RefreshAppearance()
    {
        // ===== 模型版：只做"受击闪红"，不做角色染色 =====
        //
        // 【为什么不能整套染色】
        //   旧逻辑给每个方块套 MaterialPropertyBlock 覆盖 _BaseColor（头绿/身青/炮塔金）。
        //   平口机械蛇用的是贴图材质（glTF 的 baseColorFactor + 5 张纹理），
        //   一旦被覆盖，贴图颜色会被冲成纯色；而且不同 shader 只认不同属性名，
        //   会出现"有的变有的没变"的花色错乱 ✗
        //
        // 【闪红为什么之前"失效"（本次修复的核心）】
        //   仅用 MPB 覆盖颜色属性是**乘性**的：红色乘到本身偏暗的金属贴图上，
        //   结果几乎看不出变化；再加 0.12 秒太短，视觉上等于没闪 ✗
        //
        //   【修法：临时换一个纯色自发光材质】
        //   闪红期间把 renderer 的 sharedMaterial 换成纯红 Unlit 材质，
        //   完全不吃贴图、不猜 shader 属性名 → 100% 看得见 ✓
        //   闪完换回原材质。用 sharedMaterial（不是 .material）所以不复制材质、不破坏合批。
        //   每个节点记住自己的原材质，避免头/身/尾材质不同被统一覆盖后回不去。
        if (useModelNodes)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                SnakeNode node = nodes[i];
                if (node.view == null) continue;

                Renderer r = node.view.GetComponent<Renderer>();
                if (r == null) continue;

                if (node.hitFlashTimer > 0f)
                {
                    // 第一次进入闪红：记下原材质，再换成纯红覆盖材质
                    if (node.flashOriginalMat == null)
                    {
                        node.flashOriginalMat = r.sharedMaterial;
                    }
                    r.sharedMaterial = GetFlashMaterial();

                    // MPB 也设一遍：兼容那些只读属性块的 shader，双保险
                    mpb.Clear();
                    for (int k = 0; k < ColorPropertyIds.Length; k++)
                    {
                        mpb.SetColor(ColorPropertyIds[k], hitFlashColor);
                    }
                    r.SetPropertyBlock(mpb);
                }
                else
                {
                    // 闪完：恢复原材质 + 清掉属性块，回到贴图本色
                    if (node.flashOriginalMat != null)
                    {
                        r.sharedMaterial = node.flashOriginalMat;
                        node.flashOriginalMat = null;
                    }
                    r.SetPropertyBlock(null);
                }
            }
            return;
        }

        for (int i = 0; i < nodes.Count; i++)
        {
            SnakeNode node = nodes[i];
            Renderer r = node.view.GetComponent<Renderer>();

            // —— 第 1 层：角色基础色 ——
            Color c = bodyColor;
            if (i == 0) c = headColor;                                 // 头
            else if (i == nodes.Count - 1) c = tailColor;              // 尾（以后挂蛇尾建模）
            else if (node.type == SnakeNodeType.Tower) c = towerColor; // 炮塔

            // —— 第 2 层：状态覆盖（优先级从高到低）——
            if (i == hoverNodeIndex)
            {
                // 炮塔编辑待命时鼠标指着的那一节，优先级最高：它是玩家“此刻正在做的事”。
                // 而且现在点空地也会退出待命，所以点之前必须能看清自己指着哪一节。
                c = turretHoverColor;
            }
            else if (IsStunned && i == 0)
            {
                // 眩晕是玩家此刻最需要知道的状态，优先级最高（不能被血量混合冲淡）
                c = stunColor;
            }
            else if (node.hitFlashTimer > 0f)
            {
                // 刚被咬这一口：整节闪白，让“正在被啃”一眼可见
                c = hitFlashColor;
            }
            else if (node.maxHp > 0.01f)
            {
                // 血量受损：hpRatio 从 1 掉到 0 时，颜色从基础色渐变到受损色
                c = Color.Lerp(damagedNodeColor, c, Mathf.Clamp01(node.hp / node.maxHp));
            }

            mpb.Clear();
            mpb.SetColor(BaseColorId, c);
            r.SetPropertyBlock(mpb);
        }
    }

    /// <summary>
    /// 推进“被咬闪白”的计时，并在还有节点在闪时刷新颜色。
    /// 性能习惯（重要）：没有受击时这里只做一遍循环里的 if 判断就返回，不会每帧去写
    /// MaterialPropertyBlock；只有真在闪的那零点几秒里才逐帧刷新颜色。
    /// </summary>
    void UpdateHitFlashes()
    {
        bool anyFlash = false;

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].hitFlashTimer <= 0f) continue;

            nodes[i].hitFlashTimer -= Time.deltaTime;
            if (nodes[i].hitFlashTimer < 0f) nodes[i].hitFlashTimer = 0f; // 夹到 0，避免负值残留
            anyFlash = true;
        }

        if (anyFlash) RefreshAppearance();
    }

    #endregion

    #region 对外接口（供其他脚本调用）

    /// <summary>
    /// 驻守状态（DEV-002）：按住 Shift 时为 true，由 Update 每帧刷新。
    /// 炮塔系统读这个属性决定射速倍率（移动 0.35 倍 / 驻守 100%），
    /// 所以它是一个“只读快照”，外部不要也无法修改。
    /// </summary>
    public bool IsStationary => stationary;

    /// <summary>是否处于碰撞眩晕中（撞地形或撞敌人都算；HUD、音效、炮塔都可以读它做反馈）。</summary>
    public bool IsStunned => stunTimer > 0f;

    /// <summary>是否正在冲刺（W 键加速中）。UI 可以用它做"加速中"提示。</summary>
    public bool IsDashing => dashTimer > 0f;

    /// <summary>
    /// 冲刺强度 0~1（1 = 峰值速度，0 = 完全没冲）。
    /// 【给谁用】冲刺风效（SnakeDashVFX）用它驱动拖尾透明度和粒子发射率 ——
    ///   这样特效强度和速度曲线完全同步，不会出现"速度已经降了但拖尾还很猛"的割裂 ✗
    /// 【怎么算】把当前倍率在 [1, 峰值] 区间里归一化：
    ///   倍率 1.0 → 0；峰值 → 1。
    /// </summary>
    public float DashIntensity01
    {
        get
        {
            if (dashTimer <= 0f) return 0f;
            float peak = Mathf.Max(1.01f, dashSpeedMultiplier);
            return Mathf.Clamp01((DashSpeedMultiplier() - 1f) / (peak - 1f));
        }
    }

    /// <summary>
    /// 最近一次没能移动的原因（"地图边界" / "核心" / "自己的身体" / "敌人"）。
    /// HUD 用它显示“眩晕（撞到 XXX）”，玩家不用猜是撞了什么；以后做音效/震屏也能按原因区分。
    /// </summary>
    public string LastBlockReason { get; private set; }

    /// <summary>
    /// 是否处于炮塔编辑“待命”状态（DEV-003）——按了 E、还没点左键。
    /// UI 读它显示“点击蛇身中段建造”的提示；点完（无论成败）会自动变回 false。
    /// </summary>
    public bool IsTurretEditMode => turretEditMode;

    /// <summary>建造炮塔要花多少能量（UI 显示价格、判断"买得起吗"时读它）。</summary>
    public int TurretCost => Mathf.Max(1, turretCost);

    /// <summary>长一节身体要花多少能量。</summary>
    public int GrowCost => Mathf.Max(1, growCost);

    /// <summary>
    /// 【给 UI 卡片调用】进入炮塔编辑待命。
    ///
    /// 为什么要单独开一个方法，而不是让 UI 直接调 ToggleTurretEditMode：
    ///   Toggle 是"切换"语义 —— 如果 UI 在已经待命时再调一次，会**取消**待命，
    ///   而卡片的行为是"点它就进入待命"（重复点由 UI 自己处理成取消）。
    ///   这样两边的语义不会互相干扰。
    /// </summary>
    public void EnterTurretEditFromUI()
    {
        if (turretEditMode) return;   // 已经在待命：什么都不做
        SetTurretEditMode(true, false);
    }

    /// <summary>【给 UI 卡片调用】退出炮塔编辑待命（点空地、再点卡片、建成之后都会走这里）。</summary>
    public void ExitTurretEditFromUI()
    {
        if (!turretEditMode) return;
        SetTurretEditMode(false, false);
    }

    /// <summary>
    /// 设置待命状态并给出日志反馈；justBuilt 用来把“为什么退出”写清楚。
    /// 状态变化后刷新一次颜色：悬停高亮需要立刻出现/消失。
    /// </summary>
    void SetTurretEditMode(bool on, bool justBuilt)
    {
        turretEditMode = on;

        if (on)
        {
            Debug.Log($"炮塔编辑待命：点击蛇身中段建造（{Mathf.Max(1, turretCost)} 能量 / 座，点一次后自动退出）");
        }
        else
        {
            hoverNodeIndex = -1; // 退出时清掉悬停高亮
            // 建成了才播“建造成功”音；只是取消待命就静默（否则每次按 E 取消都会响一下）
            if (justBuilt) AudioManager.Instance?.PlayBuild();
            Debug.Log(justBuilt ? "炮塔建造完成，已退出编辑待命" : "已退出炮塔编辑待命");
        }

        RefreshAppearance();
    }

    /// <summary>
    /// 把第 index 个蛇节点升级成炮塔（DEV-003）。
    /// 顺序与 RequestGrow 一致：先向 EnergyManager 扣费，扣费成功才改 type，
    /// 所以能量不足时点击完全无反应（验收标准 3），也不会出现“炮塔造了但能量没扣”的漏洞。
    /// 头尾不允许升级：蛇头是玩家操控的主体（颜色也被 RefreshAppearance 固定为头色），
    /// 蛇尾按设计要留给固定建模使用（见该方法注释），因此只有中段能改炮塔。
    /// index：节点索引（0 = 蛇头）。返回是否升级成功，方便以后接音效/UI 反馈。
    /// </summary>
    /// <summary>
    /// 这个节点现在能不能升级成炮塔（含“能量是否够”）——**悬停高亮与真正建造共用同一套判定**。
    /// 为什么要抽出来：两处判定若各写一遍，迟早出现“高亮了却建不了”或“没高亮反而能建”的不一致。
    /// </summary>
    bool CanUpgradeToTurret(int index)
    {
        if (index < 0 || index >= nodes.Count) return false;        // 索引失效：节点可能刚被敌人咬断
        if (index == 0 || index == nodes.Count - 1) return false;   // 蛇头 / 蛇尾不可升级
        if (nodes[index].type == SnakeNodeType.Tower) return false; // 已经是炮塔
        if (energy == null) return false;                           // 没接能量账本

        return energy.DefenseEnergy >= Mathf.Max(1, turretCost);     // 能量够不够（不够就不高亮）
    }

    /// <summary>
    /// 把第 index 个蛇节点升级成炮塔（DEV-003）。
    /// 顺序与 RequestGrow 一致：先判断能量、再扣费，**扣费成功才改 type**，
    /// 所以能量不足时点击完全无反应（验收标准 3），也不会出现“炮塔造了但能量没扣”的漏洞。
    /// 头尾不允许升级：蛇头是玩家操控的主体（颜色也被 RefreshAppearance 固定为头色），
    /// 蛇尾按设计要留给固定建模使用（见该方法注释），因此只有中段能改炮塔。
    /// index：节点索引（0 = 蛇头）。返回是否升级成功，方便以后接音效/UI 反馈。
    /// </summary>
    public bool TryUpgradeNodeToTurret(int index)
    {
        if (index < 0 || index >= nodes.Count) return false;        // 索引失效：节点可能刚被敌人咬断
        if (index == 0 || index == nodes.Count - 1) return false;   // 蛇头 / 蛇尾不可升级
        if (nodes[index].type == SnakeNodeType.Tower) return false; // 已经是炮塔：不重复扣费
        if (energy == null) return false;                           // 没接能量账本：不出错也不白送

        int cost = Mathf.Max(1, turretCost); // 与 growCost 同理：防止误设 0 导致免费建造

        if (energy.DefenseEnergy < cost)
        {
            // 能量不足：明确提示（悬停高亮同样不会亮，两者表现一致，玩家不会困惑）
            AudioManager.Instance?.PlayError(); // “不行”的声音，比只看日志快得多
            Debug.Log($"能量不足，无法建造炮塔（需要 {cost}，当前 {energy.DefenseEnergy}）");
            return false;
        }

        if (!energy.TrySpend(cost)) return false; // 双保险：真正扣费成功才继续

        nodes[index].type = SnakeNodeType.Tower;
        RefreshAppearance(); // 立刻染成炮塔金，给玩家即时反馈
        return true;
    }

    /// <summary>
    /// 只读访问蛇的全部节点（索引 0 = 蛇头），供炮塔系统遍历“哪些节点是炮塔”。
    /// 用 IReadOnlyList 而不是直接暴露 List：外部只能读、不能增删，
    /// 蛇身结构的修改必须走 DoMove / BreakAt，避免别的系统从外部改坏蛇。
    /// </summary>
    public IReadOnlyList<SnakeNode> Nodes => nodes;

    /// <summary>
    /// 蛇身总长度（世界单位）：节数 × 节距。
    /// 【给甩尾技能用】甩尾是靠"身体扫过去"，蛇越长能扫到的范围越大，
    ///   所以技能的扇形半径应该跟着这个值走，而不是写死一个数字 ✓
    /// </summary>
    public float BodyLengthWorld => Mathf.Max(0, nodes.Count - 1) * Mathf.Max(0.05f, bodySpacing);

    /// <summary>
    /// 蛇尾的世界位置（显示位置，含甩尾弯曲）。
    /// 【给甩尾技能用】判断"身体朝哪边扫"要用"头 → 尾"的方向，
    ///   而不是"前进方向"——身体在蛇头**后面**，用前进方向会把判定打到前方去 ✗
    /// </summary>
    public Vector3 TailDisplayWorldPos =>
        nodes.Count > 0 ? DisplayPosOf(nodes.Count - 1) : HeadViewWorldPos;

    /// <summary>身体每节的间距（世界单位）。甩尾技能用它算"判定半径下限"。</summary>
    public float BodySpacing => Mathf.Max(0.05f, bodySpacing);

    /// <summary>
    /// 取第 index 节的**显示位置**（含甩尾弯曲）。
    /// 【给甩尾技能用】判定要"以视觉为准"，所以必须用弯曲后的位置，
    ///   用逻辑位置会导致"身体弯了、判定还在直线上" ✗
    /// </summary>
    public Vector3 NodeDisplayWorldPos(int index) => DisplayPosOf(index);

    /// <summary>
    /// 取第 index 个节点对应炮台模型的**世界位置**（枪口位置）；没有炮台则返回节点自身位置。
    ///
    /// 【为什么需要这个接口】炮台是挂在蛇身之上的独立物体（turretViews，含底座抬高），
    ///   TurretSystem 发子弹时要用它当枪口，否则子弹会从蛇身里钻出来 ✗
    ///   但 turretViews 是私有的，所以由蛇自己提供一个查询入口。
    /// </summary>
    public Vector3 GetTurretMuzzle(int index)
    {
        if (index >= 0 && index < turretViews.Count && turretViews[index] != null)
        {
            return turretViews[index].transform.position;
        }
        // 兜底：没有炮台模型（比如没配 prefab）时用节点位置
        if (index >= 0 && index < nodes.Count) return nodes[index].viewWorldPos;
        return transform.position;
    }

    /// <summary>
    /// 蛇头所在格子的世界坐标（逻辑格子 → 世界坐标）。
    /// 注意它是“离散”的：每 moveInterval 秒才整体跳一格，所以适合做逻辑判断与落点计算，
    /// 不适合直接给相机跟随（那样相机会一格一格地窜，见 HeadViewWorldPos）。
    /// 蛇被完全咬光时退回地图中心（而不是本组件自身位置），免得调用方拿到越界坐标。
    /// </summary>
    public Vector3 HeadWorldPos => nodes.Count > 0
        ? GridWorld(nodes[0].gridPos)
        : grid.GridToWorld(new Vector2Int((grid.Width - 1) / 2, (grid.Height - 1) / 2));

    /// <summary>
    /// 蛇头当前朝向（世界空间的单位向量，XZ 平面）。
    /// 【给谁用】冲刺风效要让粒子朝"身后"喷，需要知道前方是哪个方向 —— 取反即可。
    /// </summary>
    public Vector3 MoveDirectionWorld => moveDirSmooth;

    /// <summary>
    /// 蛇头方块的“表现位置”：3D 方块当前实际所在的世界坐标（已被 UpdateViews 逐帧平滑插值过）。
    /// 与 HeadWorldPos 的区别就是“表现层 vs 逻辑层”这一课：
    ///   HeadWorldPos     = 逻辑格子的最终位置，每 moveInterval 跳一次（台阶式、离散）；
    ///   HeadViewWorldPos = 方块被插值拖动后的连续位置，也就是玩家眼睛看到的那个位置。
    /// 跟随相机要用这个：跟离散值会得到“窜一下、停一下”的顿挫感。
    /// 方块引用意外丢失时退回逻辑格子位置，保证调用方拿到的永远是有效坐标。
    /// </summary>
    public Vector3 HeadViewWorldPos =>
        nodes.Count > 0 && nodes[0].view != null
            ? nodes[0].view.transform.position
            : HeadWorldPos;

    /// <summary>
    /// 玩家点按 Space 请求生长 1 节（DEV-001）：
    /// 先向 EnergyManager 扣费，扣费成功才预约 growthPending。
    /// 与 Grow() 的区别是这里“先花钱、后长节”——TrySpend 返回 false 时什么都不改，
    /// 保证能量不足时按键完全无效果（验收标准 1、2），也不会出现白送一节蛇身的漏洞。
    /// 真正的节点在下一个移动节拍 DoMove 时才创建（下一拍长出一节，验收标准 2）。
    /// </summary>
    public void RequestGrow()
    {
        // 没接线：静默忽略。Start 里已经警告过一次，这里再报会每按一次刷一条日志
        if (energy == null) return;

        // 防御：策划把 growCost 误设成 0 或负数时，TrySpend(0) 会返回 true 变成“免费生长”，
        // 直接把能量经济打穿。这里夹到最小 1，宁可多扣一点也不给白送。
        int cost = Mathf.Max(1, growCost);

        if (!energy.TrySpend(cost))
        {
            // 能量不足：不改任何状态（按键无效果），只留一条开发者提示方便调试
            AudioManager.Instance?.PlayError(); // 生长失败也要有一声“不行”
            Debug.Log($"能量不足，无法生长（需要 {cost}，当前 {energy.DefenseEnergy}）");
            return;
        }

        growthPending++; // 扣费成功：预约一节，等下一个节拍真正长出来
        AudioManager.Instance?.PlayBuild(); // 生长成功：和建造共用“成功”音（都是投入资源变强）
    }

    /// <summary>
    /// 【免费生长原语】直接预约 1 节生长，不扣能量。
    /// 注意：V2 经济重构后，吃能量球不再调用它（吃球只加能量）；
    /// 玩家主动生长请走 RequestGrow()（会向 EnergyManager 扣费）。
    /// 保留它是给“奖励关送节 / 剧情送节 / 调试指令”这类无需付费的场景留入口，
    /// 若确认不再需要可以删掉——删之前先全局搜索 “Grow(” 确认没有调用方。
    /// </summary>
    public void Grow()
    {
        growthPending++;
    }

    /// <summary>蛇头当前所在格子（由世界坐标现算，供能量系统 / UI 使用）。</summary>
    public Vector2Int HeadGridPos => nodes.Count > 0
        ? grid.WorldToGrid(nodes[0].viewWorldPos)
        : new Vector2Int(-1, -1);

    /// <summary>蛇当前长度（节点数）；供 UI / 失败判定使用。</summary>
    public int NodeCount => nodes.Count;

    /// <summary>
    /// 某格子是否被蛇身占据。
    ///
    /// 【自由移动下为什么改成现算】
    ///   蛇的位置是世界坐标，不再维护 gridPos。这个接口是给**敌人 BFS 寻路**用的，
    ///   它必须问"这一格能不能走"，所以把每个节点的世界位置反推成格子再比 ✓
    ///
    /// 【为什么用"圆形覆盖"而不是"取整后相等"】
    ///   只把世界坐标取整成格子，斜着走时身体会在两格之间跳来跳去 ✗
    ///   改成"节点到格心的距离 < 半径就算占据"：一条斜线会占据它经过的多个格子，
    ///   敌人才会正确地"绕开蛇身"，而不是从缝隙里穿过去 ✓
    ///   （这就是你之前担心的"精度问题"的正解：不是不用格子，而是用距离判断哪些格子被占）
    /// </summary>
    public bool Occupies(Vector2Int p)
    {
        if (nodes.Count == 0) return false;

        // 格子中心的世界坐标
        Vector3 cellCenter = grid.GridToWorld(p);

        // 覆盖半径：约半格 + 一点余量，保证斜线经过的格子都被覆盖
        float cover = grid.CellSize * 0.5f + 0.12f;
        float coverSqr = cover * cover;

        for (int i = 0; i < nodes.Count; i++)
        {
            Vector3 w = nodes[i].viewWorldPos;
            float dx = w.x - cellCenter.x;
            float dz = w.z - cellCenter.z;
            if (dx * dx + dz * dz < coverSqr) return true;
        }
        return false;
    }

    /// <summary>
    /// 找出“离某个世界坐标最近”的蛇身节点索引；超过点选半径则返回 -1。
    /// 只比较 XZ 平面：方块被抬高了半个身位（见 GridWorld），让 y 参与比较会引入固定偏差。
    /// 用“最近的”而不是“格子完全相等”：鼠标不可能正好点在方块正中心，
    /// 取最近的那个更宽容、也更符合直觉（等价于给每个方块一个圆形点击区）。
    /// </summary>
    int FindNearestNodeIndex(Vector3 worldPoint)
    {
        int best = -1;
        float bestSqr = turretClickRadius * turretClickRadius; // 同时用作“当前最近距离”和“最大允许距离”

        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].view == null) continue;

            Vector3 p = nodes[i].view.transform.position;
            float dx = p.x - worldPoint.x;
            float dz = p.z - worldPoint.z;
            float sqr = dx * dx + dz * dz;

            if (sqr > bestSqr) continue; // 超出点选半径（含“不比已知的更近”）：跳过

            bestSqr = sqr;
            best = i;
        }

        return best;
    }

    /// <summary>找到占据某格的节点在列表中的索引；没有则返回 -1。</summary>
    int FindNodeIndex(Vector2Int pos)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].gridPos == pos) return i;
        }
        return -1;//防御性编程，"敌人决定攻击某格" 和 "`DamageNodeAt` 真正结算 " 之间有时间差，这期间节点可能已经不存在了
    }

    /// <summary>
    /// 对**指定索引**的蛇节点造成伤害（敌人啃蛇身时调用）。
    ///
    /// 【为什么需要这个重载，而不是只用 DamageNodeAt(格子)】
    ///   蛇的方块是在格子之间**平滑滑行**的：任何时刻它的"逻辑格"已经走到下一格，
    ///   而玩家看到的还在半路上。如果敌人按"逻辑格"选目标，
    ///   就会出现"看着在啃面前这节，实际啃的是后面那节" ✗（和炮塔点选是同一个坑）。
    ///   所以敌人应当先按**视觉位置**选中"我看到的那一节"，记住它的**索引**，
    ///   然后每次啃咬都作用于这个索引 —— 这样不管蛇怎么滑，咬的永远是同一节。
    ///
    /// 索引越界（节点刚好被咬断）时返回 false，调用方据此重新选目标。
    /// </summary>
    public bool DamageNodeByIndex(int index, float damage)
    {
        if (index < 0 || index >= nodes.Count) return false; // 节点已被咬断：让调用方重新选

        nodes[index].hp -= damage;
        nodes[index].hitFlashTimer = hitFlashDuration;

        if (nodes[index].hp <= 0f)
        {
            BreakAt(index);
            return true;
        }

        RefreshAppearance();
        return false;
    }

    /// <summary>
    /// 对某格上的蛇节点造成伤害（敌人啃蛇身时调用）。
    /// damage：本次伤害量（普通兵 0.5、破坏者 1）。
    /// 返回该节点是否因此被摧毁。
    /// </summary>
    public bool DamageNodeAt(Vector2Int pos, float damage)
    {
        int idx = FindNodeIndex(pos);
        if (idx < 0) return false;

        nodes[idx].hp -= damage;
        nodes[idx].hitFlashTimer = hitFlashDuration; // 立刻闪一下：让“正在被啃”在画面里即时可见

        if (nodes[idx].hp <= 0f)
        {
            BreakAt(idx); // 内部会刷新颜色；这一节随即从列表和画面上消失
            return true;
        }

        RefreshAppearance(); // 没断：刷新颜色，让“血量变少 → 颜色越暗”的效果生效
        return false;
    }

    /// <summary>
    /// 蛇身断裂：从 index 节点开始，该节点及其后所有节点全部消失。
    /// 数据从列表移除、对应 3D 方块 Destroy；这是“敌人咬断蛇身”的惩罚，
    /// 后半段一次性损失，惩罚明显。炮塔节点被毁也走这里。
    /// </summary>
    void BreakAt(int index)
    {
        // 【判断尾巴是否一起被咬掉】
        //   BreakAt 是从 index 一直删到最后一节，所以只要 index <= 原来的最后一节，
        //   尾巴必然在删除范围内 → 尾巴没了。
        //   但要排除"只删了头"这种极端情况（index==0 且只有 1 节）：那时蛇已经没了，
        //   尾巴状态无意义，下面 nodes.Count==0 会单独结算。
        bool tailWasLost = hasTail && index >= 1 && index <= nodes.Count - 1 && nodes.Count > 1;

        // 从最后一节往前删到 index（倒序删除，列表索引不会错乱）
        for (int i = nodes.Count - 1; i >= index; i--)
        {
            if (nodes[i].view != null) Destroy(nodes[i].view);
            nodes.RemoveAt(i);
        }

        if (tailWasLost)
        {
            // 尾巴没了：剩下的最后一节保持身段模型，不再补一个新尾巴。
            // 下一次生长会把新节直接作为尾巴（见 UpdateFreeMovement 里的生长分支）。
            hasTail = false;
        }

        SyncNodeModels();   // 角色重算（此时最后一节会保持 Body）
        RefreshAppearance();

        // 保护：只剩蛇头（或整条没了）→ 蛇实质上已无法继续游戏。
        // 【按玩法约定】"有蛇头 + 至少一个蛇身"就能正常游戏；
        //   尾巴不是必需（尾巴断了只是暂时没有尾巴），所以这里不把"没尾巴"当失败 ✓
        //   完整失败结算由 GameManager（M5）接入，这里先记录警告。
        if (nodes.Count <= 1)
        {
            Debug.LogWarning("蛇只剩蛇头（或已被完全摧毁），应结算失败！");
        }
    }

    #endregion
}
