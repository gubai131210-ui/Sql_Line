# 偏心 X/Y 算法说明（机台角序）



> 本文档记录 Sql_Line 同心度雷达所用偏心坐标算法，防止后期遗忘。  

> 实现类：`Helpers/EccentricityXyCalculator.cs`  

> 存储字段：`dbo.ShapingRecord.EccentricX` / `EccentricY`  

> **交互原理说明（HTML）**：  
> - [`偏心XY基准圆心演示.html`](偏心XY基准圆心演示.html) — **推荐先看**：基准圆心 O vs 实际圆心 C，投影理解 X/Y  
> - [`偏心XY算法原理交互说明.html`](偏心XY算法原理交互说明.html) — 谐波/投影数学细节  
> - Python 科普动画（3Blue1Brown 分镜）：[`eccentric_xy_demo.py`](eccentric_xy_demo.py)  
>   `python eccentric_xy_demo.py` — 8 幕逐步/自动播放，投影与谐波累加可视化；`--save` 导出 GIF



---



## 1. 现场测法（必须先分清两层相减）



圆柱侧边固定 **上、下两只测距激光**。工件每转 **30°** 采一次，共 12 次，原始 24 路。



PLC 交给本程序的 12 点是 **上减下**（采集入库为 `|raw|×0.01`，无符号）：



\[

P_k = |U_k - L_k| \quad (k=1,\ldots,12)

\]



**禁止**把 \(P_k\) 当成「圆周上某一点的单侧半径」。\(P_k\) 已经是该转角下的上下差幅值。



拟合 **直接使用** \(P_k\)，**不取反**（\(D = P\)）。



第二层（本算法）再在转角相差 180° 的两点之间做对径：点 1↔7、2↔8、…。那不是又做一次上下减。



---



## 2. 背景与目标



对每一笔 12 点 \(P_1\sim P_{12}\)，对 **12 点一次谐波**（与 6 组有符号对径差代数等价）得到 \((X,Y)\)。



- 用途：6 点对径差雷达图例；写入数据库。

- 本阶段不对标三次元带符号的 X/Y。

- 6 点雷达径向仍画 \(\lvert P_i-P_{i+6}\rvert\)。



---



## 3. 已确认决策



| 项 | 选择 |

|----|------|

| PLC 12 点含义 | 上减下幅值 \(P=\|U-L\|\)（现场） |

| 拟合输入 | **D = P**（不取反） |

| 拟合方式 | **12 点一次谐波**；与 \(E_i=P_i-P_{i+6}\) 再 6 项求和 **代数等价** |

| 量级 / 除以 2 | **仍不除 2** |

| 角定义 | **2B** 机台角序 |

| 入库精度 | `DECIMAL(18,8)`，远离 0 舍入 8 位 |

| 对标三次元 | 本阶段不做 |



---



## 4. 输入与角



- 输入：`ShapingRecord.Points[0..11]` ↔ \(P_1\sim P_{12}\)

- 点 \(k\) 机台角：\(\theta_k = 90°+30°\cdot k\)（点 12 ≡ 90°）



| \(k\) | \(\theta_k\) |

|------|-------------|

| 1～12 | 120, 150, 180, 210, 240, 270, 300, 330, 0, 30, 60, 90 |



---



## 5. 公式



\[

X = \frac{1}{3}\sum_{k=1}^{12} P_k\cos\theta_k, \qquad

Y = \frac{1}{3}\sum_{k=1}^{12} P_k\sin\theta_k

\]



等价写法：



\[

E_i = P_i - P_{i+6},\quad i=1,\ldots,6

\]



\[

X = \frac{1}{3}\sum_{i=1}^{6} E_i\cos\theta_i, \qquad

Y = \frac{1}{3}\sum_{i=1}^{6} E_i\sin\theta_i

\]



系数 \(1/3\) 来自 \(\sum_{k=1}^{12}\cos^2\theta_k = 6\)，再为保持量级多乘 2：\(\frac{2}{6}=\frac{1}{3}\)。**不是**几何上的「除以 2」。



实现细节：



- `cos/sin` 表预计算；0°/90°/180°/270° 用精确 0、±1

- 12 项用 Kahan 补偿求和

- `TryComputeDecimal`：`MidpointRounding.AwayFromZero`，8 位

- **PLC 12 点缩放**：`|raw| × 0.01`，保留 4 位小数（入库无符号）。方向信息来自对径差 \(P_i-P_{i+6}\) 的有符号差。



直流项与 \(\cos/\sin\) 正交，不进入 \(X,Y\)。



---



## 6. 与界面的关系



| 图 | 行为 |

|----|------|

| 12 点雷达 | 图例圆度，逻辑不变 |

| 6 点对径差雷达 | 径向 \(\lvert P_i-P_{i+6}\rvert\)；图例 `X,Y,D`（4 位去尾零）；悬浮 6 位 |

| 入库 | Insert 前计算 X/Y/D；已有库请执行增量 SQL |

| 历史 NULL | 刷新雷达按 Points 重算 X/Y/D 仅显示 |

| 入料对比摘要 | PLC/MES 偏心 X/Y/D（图例短格式）+ ΔX/ΔY/ΔD |

| MES 基准入库 | MES 同步 Success 时写入 `SnMesProfile.MesEccentricX/Y/D` |



---



## 6.1 偏移直径 D（与测距幅值 P 区分）



由已算出的偏心坐标派生（**不改 X/Y 谐波公式**）：



\[

D = 2\sqrt{X^2 + Y^2}

\]



- 物理含义：偏心向量长度的 **2 倍**（偏移直径）
- 界面显示：`D=XXX`（与 X/Y 共用图例/悬浮/导出分层）
- 文档中 **\(P_k\)** 仍指 PLC 12 点测距幅值；**\(D\)** 专指本节的偏移直径，二者不要混用



---



## 7. 数据库字段



### ShapingRecord（PLC）



| 列 | 类型 | 说明 |

|----|------|------|

| `EccentricX` | `DECIMAL(18,8) NULL` | 算法 \(X\) |

| `EccentricY` | `DECIMAL(18,8) NULL` | 算法 \(Y\) |

| `EccentricD` | `DECIMAL(18,8) NULL` | 偏移直径 \(D=2\sqrt{X^2+Y^2}\) |



### SnMesProfile（MES）



| 列 | 类型 | 说明 |

|----|------|------|

| `MesEccentricX` | `DECIMAL(18,8) NULL` | MES 经 `ToRadarSlots` + `Abs` 后的 \(X\) |

| `MesEccentricY` | `DECIMAL(18,8) NULL` | 同上 \(Y\) |

| `MesEccentricD` | `DECIMAL(18,8) NULL` | 同上偏移直径 \(D\) |



- PLC 新建库：`TongXinDu_Init.sql`

- PLC 已有库无 X/Y：`ShapingRecord_AddEccentricXY.sql`

- PLC 已有库无 D：`ShapingRecord_AddEccentricD.sql`

- PLC 已有库 X/Y 仍是 4 位：`ShapingRecord_WidenEccentricXY.sql`

- MES 已有库无 X/Y：`SnMesProfile_AddEccentricXY.sql`

- MES 已有库无 D：`SnMesProfile_AddMesEccentricD.sql`（**不修改** `SnMesProfile_Create.sql`）



点数非法（≠12）时不写假 0，字段保持 `NULL`。



---



## 8. 禁止事项



1. 禁止用绝对值对径差作为拟合输入

2. 禁止对 \(E_i\) 或 \(X,Y\) 再 `/2`

3. 禁止用「点1=0°朝右」角表

4. 禁止把 PLC 的 \(P_k\) 直接当半径做圆度极径（圆度另算）

5. 禁止改坏 12 点圆度图例与 6 点绝对值雷达形状

6. 禁止把上下差与「再转 180° 的对径差」混成同一次相减

7. 禁止在拟合时对 \(P_k\) 再取反（\(D=P\)）



---



## 9. 数据流



```

PLC 24 路 → 12 点 P=|Up−Down|（入库）

              ↓

    12 点一次谐波 / 对径差  →  (X,Y)  →  D=2√(X²+Y²)  → DB + 6点图例

              ↓

         |Pi−Pi+6| → 6点雷达径向

```



---



## 10. MES 项号与 PLC 雷达点对径对照



MES `tongxin difference1～12` 与 PLC 点号 **不是 1:1**。入料对比与 `MesEccentricX/Y` 必须先 `MesPlcPointMapper.ToRadarSlots`，再对槽位逐项 `Abs`，最后调用本算法。



| PLC 雷达点 | MES 项 | 对径 PLC 点 | 对径 MES 项 |

|-----------|--------|------------|------------|

| 1 | difference2 | 7 | difference8 |

| 2 | difference1 | 8 | difference7 |

| 3 | difference12 | 9 | difference6 |

| 4 | difference11 | 10 | difference5 |

| 5 | difference10 | 11 | difference4 |

| 6 | difference9 | 12 | difference3 |



**注意：** difference1 与 difference7 在物理上是对径，但重排后对应 **PLC 点 2 与点 8**（\(E_2=P_2-P_8\)），**不是**点 1 与点 7。


