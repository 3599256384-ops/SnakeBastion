using System;
using System.Collections.Generic;
using UnityEngine;

/* =====================================================================
 * 寻路工具 Pathfinding（静态类 static class）
 * ---------------------------------------------------------------------
 * 【为什么是静态类】
 *   寻路本身不保存任何“自己的状态”：给它地图尺寸、起点、终点、障碍，它就算路。
 *   这种“纯函数工具”适合写成 static：
 *     - 不需要挂到 GameObject、不需要在 Inspector 拖引用；
 *     - 任何脚本直接 Pathfinding.FindNextStep(...) 调用，就像 Mathf.Max(...) 一样；
 *     - 全局只有一份，省内存。
 *
 * 【算法：BFS 广度优先搜索（Breadth-First Search）】
 *   从起点一圈圈向外扩散（像水波/涟漪），第一次碰到终点时，经过的圈层数就是最少步数，
 *   所以在“每走一步代价都相同”的格子图上，BFS 一定给出最短路径。
 *   - frontier（前沿队列 Queue）：已经发现、等待继续向外扩展的格子；
 *   - cameFrom（来源表 Dictionary）：记录每个格子是“从哪个格子走过来的”，
 *     找到终点后，沿它一步步倒推回起点，就还原出了路径。
 *
 * 【热路径与 GC（垃圾回收）】
 *   敌人很多、每 0.5 秒各算一次。若每次都 new 队列/字典，会频繁产生垃圾对象，
 *   导致 GC 卡顿（这就是“热路径”——被高频执行的代码，要格外在意分配）。
 *   这里把容器做成 static 并复用，每次先 Clear 再用，不产生新对象。
 *   注意：static 容器被所有调用共享，因此不能“嵌套调用 / 多线程同时调用”；
 *   我们在主线程里一个敌人一个敌人顺序算，是安全的。
 *
 * 【（解决“无脑围死必胜”漏洞）】
 *   若终点(核心)根本不可达，BFS 会在“所有可达格子”里，挑离终点曼哈顿距离最近的那个，
 *   让敌人先走过去——它会紧贴挡住路的蛇身，敌人脚本据此改为啃蛇身，而不是卡死。
 * ===================================================================== */
public static class Pathfinding
{
    // 四个移动方向（上/下/左/右）。static readonly 数组全局只建一次。
    static readonly Vector2Int[] Directions =
    {
        Vector2Int.up, Vector2Int.down, Vector2Int.left, Vector2Int.right
    };

    // —— 复用容器：避免每次寻路都 new，减少 GC（见上方“热路径”说明）——
    static readonly Queue<Vector2Int> frontier = new Queue<Vector2Int>();
    static readonly Dictionary<Vector2Int, Vector2Int> cameFrom = new Dictionary<Vector2Int, Vector2Int>();//键值对，（键：位置 ，值：从哪里来）

    // —— 复用容器：DistancesFrom 用的“距离图”（键：格子，值：从起点走过来的步数）——
    // 单独开一个字典，是为了让“一次 BFS 拿到多个目标的距离”这件事不干扰 FindNextStep 的回溯数据。
    static readonly Dictionary<Vector2Int, int> distMap = new Dictionary<Vector2Int, int>();

    /// <summary>
    /// BFS 寻路，返回“从 start 出发下一步该走到哪个格子”。
    /// 参数：
    ///   width/height：地图尺寸（合法格子范围 0..width-1、0..height-1）
    ///   start：起点（敌人当前所在格）
    ///   goal ：终点（敌人的进攻目标格，通常是核心四邻之一）
    ///   isBlocked：一个“判断某格是不是障碍”的方法（由敌人传入，通常是“是否被蛇身占据”）
    /// 返回值含义（敌人脚本据此决策）：
    ///   - 普通格子：下一步移动目标；
    ///   - 返回值 == start（原地）：已经走到“最贴近目标的可行格”，无法再靠近；
    ///   - null：连一步都动不了（被彻底封死）。
    /// </summary>
    public static Vector2Int? FindNextStep(
        int width, int height,
        Vector2Int start, Vector2Int goal,
        Func<Vector2Int, bool> isBlocked)
    {
        // 已经站在目标上：不需要再移动
        if (start == goal) return null;

        bool goalReached = Explore(width, height, start, goal, isBlocked);

        // 确定要回溯到的目标：
        //   能到终点 -> 回溯终点；到不了 -> 回溯“可达格子中离终点最近的那个”
        Vector2Int backtrackTarget;
        if (goalReached)
        {
            backtrackTarget = goal;
        }
        else
        {
            // cameFrom 里只有起点：四周全被封死，没有任何可去的格子
            if (cameFrom.Count <= 1) return null;

            backtrackTarget = FindClosestReachableToGoal(goal);
        }

        return FirstStepFrom(start, backtrackTarget);
    }

    /// <summary>
    /// 从 start 走到 goal 的**最短步数**（只走上下左右、绕开障碍）。
    /// 返回 **-1 表示不可达**（例如核心被蛇完全围死）。
    ///
    /// 用途：敌人用它比较“绕路”与“拆墙”的代价 ——
    ///   绕行额外步数 = DistanceTo(…, goal) - 曼哈顿距离(start, goal)，
    ///   超过容忍度就干脆啃掉挡路的那节蛇身（见 EnemyAI.RequestNext）。
    /// </summary>
    public static int DistanceTo(
        int width, int height,
        Vector2Int start, Vector2Int goal,
        Func<Vector2Int, bool> isBlocked)
    {
        if (start == goal) return 0;

        if (!Explore(width, height, start, goal, isBlocked)) return -1; // 不可达

        // 沿 cameFrom 从 goal 倒推回 start，数一共几步
        int steps = 0;
        Vector2Int node = goal;
        while (cameFrom[node] != start)
        {
            node = cameFrom[node];
            steps++;
        }
        return steps + 1;
    }

    /// <summary>
    /// 从 start 做**一次** BFS，返回“每个可达格到 start 的最短步数”。
    ///
    /// 用途：敌人在核心四邻里挑进攻目标时，4 个候选格**共用这一次搜索结果**就够了 ——
    /// 若对每个候选格各调一次 DistanceTo，一次决策要跑 5 次 BFS；用这个接口只要 1 次。
    ///
    /// ⚠️ 返回的是**静态复用容器**：只能在本次调用后**立刻读取**，不要保存引用跨调用使用
    /// （下一次任何 BFS 都会把它清空重填）。**不可达的格子不会出现在字典里** ——
    /// 所以“查不到”就等于“不可达”，不需要额外的 -1 约定。
    /// </summary>
    public static Dictionary<Vector2Int, int> DistancesFrom(
        int width, int height, Vector2Int start,
        Func<Vector2Int, bool> isBlocked)
    {
        distMap.Clear();
        distMap[start] = 0;

        frontier.Clear();
        frontier.Enqueue(start);

        while (frontier.Count > 0)
        {
            Vector2Int current = frontier.Dequeue();
            int currentDist = distMap[current];

            for (int i = 0; i < Directions.Length; i++)
            {
                Vector2Int next = current + Directions[i];

                if (next.x < 0 || next.x >= width || next.y < 0 || next.y >= height) continue; // 越界
                if (isBlocked(next)) continue;                    // 障碍（蛇身 / 核心格）
                if (distMap.ContainsKey(next)) continue;          // 已访问过

                distMap[next] = currentDist + 1;                  // 邻居比当前格多走一步
                frontier.Enqueue(next);
            }
        }

        return distMap;
    }

    /// <summary>
    /// 一次 BFS：从 start 向外扩散，结果写进静态复用的 cameFrom；返回是否到达 goal。
    /// 抽出来的意义：FindNextStep（要“下一步”）与 DistanceTo（要“步数”）共用同一份搜索逻辑，
    /// 避免两处实现各自演化、慢慢跑偏（这正是这个项目反复强调的“判定只写一遍”）。
    ///
    /// 注意：两个公开方法都写同一份静态容器，所以**不要交错使用它们的中间结果** ——
    /// 现有用法都是“搜完立刻用”，不会跨调用保留数据（若以后要同时保留两份结果，得再开一组容器）。
    /// </summary>
    static bool Explore(
        int width, int height,
        Vector2Int start, Vector2Int goal,
        Func<Vector2Int, bool> isBlocked)
    {
        // 清空复用容器。Clear 只重置计数、不释放底层数组/桶，
        // 之前申请的容量保留下来，下次直接使用 —— 这正是“容器复用”。
        frontier.Clear();
        cameFrom.Clear();

        frontier.Enqueue(start);
        cameFrom[start] = start; // 起点来源指向自己，作为回溯时的终止标记

        // BFS 主循环：不断取出队首格子，把它四个方向中
        // “在地图内、不是障碍、还没访问过”的邻居记录并入队
        while (frontier.Count > 0)
        {
            Vector2Int current = frontier.Dequeue();

            if (current == goal) return true; // 找到终点：提前结束

            for (int i = 0; i < Directions.Length; i++)
            {
                Vector2Int next = current + Directions[i];

                if (next.x < 0 || next.x >= width || next.y < 0 || next.y >= height) continue; // 越界
                if (isBlocked(next)) continue;                    // 障碍（蛇身 / 核心格）
                if (cameFrom.ContainsKey(next)) continue;         // 已访问过

                cameFrom[next] = current; // 记录“next 是从 current 走过来的”
                frontier.Enqueue(next);
            }
        }

        return false;
    }

    /// <summary>
    /// 从 start 出发、沿 cameFrom 回溯到 target 时，路径上的**第一步**是哪一格。
    /// （`cameFrom[start] == start` 是回溯的终止标记，见 Explore。）
    /// </summary>
    static Vector2Int FirstStepFrom(Vector2Int start, Vector2Int target)
    {
        Vector2Int node = target;
        while (cameFrom[node] != start)
        {
            node = cameFrom[node];
        }
        return node;
    }

    /// <summary>
    /// 在本次 BFS 已访问的所有格子里，找离 goal “曼哈顿距离”最近的格子。
    /// 曼哈顿距离 = |x差| + |y差|（只能上下左右走时，两点间的真实步数）。
    /// 用途：核心被蛇完全围死时，让敌人走到最贴近核心的那一层，再攻击蛇身。
    /// </summary>
    static Vector2Int FindClosestReachableToGoal(Vector2Int goal)
    {
        Vector2Int best = default;
        int bestDist = int.MaxValue;

        foreach (Vector2Int cell in cameFrom.Keys)
        {
            int dist = Mathf.Abs(cell.x - goal.x) + Mathf.Abs(cell.y - goal.y);
            if (dist < bestDist)
            {
                bestDist = dist;
                best = cell;
            }
        }
        return best;
    }
}