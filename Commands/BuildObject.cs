using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using LibreMetaverse;

namespace SecondBot.Client {

    // サンドボックスで小さなオブジェクトを作って遊ぶ。
    //
    // セキュリティの前提 (設計時にGeminiのレビューを受けた):
    // - 巡回設定で Kind="sandbox" と明記された場所でのみ作る。
    // - 作る前に区画の作成権限 (CreateObjects / CreateGroupObjects) を確認する。
    // - プリム1個、サイズは各辺0.1m〜3mに制限。臨時 (Temporary) 属性で自動消滅。
    // - スクリプトは固定テンプレートのみ。チャットやLLMから任意の本文は受け取らない。
    //   全テンプレートに llDie() の自己消滅タイマーを含める。
    // - 30分に1個まで、同時存在は最大3個。名前と説明に持ち主と消滅予定を書く。
    public class BuildObject {
        private readonly MyClient mclient;
        private DateTime lastBuild = DateTime.MinValue;
        private readonly List<DateTime> builtAt = new List<DateTime>();
        private Timer moveTimer; // GCされないよう保持する
        private Timer watchTimer;
        private readonly List<uint> createdLocalIds = new List<uint>();
        private Timer cleanupTimer;

        private class Template {
            public string Name = "";
            public string EnglishName = ""; // オブジェクト名用 (日本語は文字化けするため)
            public PrimType Type;
            public Vector3 Scale;
            public string Script = "";
        }

        private static readonly Template[] Templates = {
            new Template {
                Name = "回転する椅子",
                EnglishName = "rotating chair",
                Type = PrimType.Cylinder,
                Scale = new Vector3(0.8f, 0.8f, 0.5f),
                Script = "default{state_entry(){llSitTarget(<0,0,0.6>,ZERO_ROTATION);"
                    + "llTargetOmega(<0,0,1>,0.5,1.0);llSetTimerEvent(1800);}"
                    + "timer(){llDie();}}",
            },
            new Template {
                Name = "箱",
                EnglishName = "box",
                Type = PrimType.Box,
                Scale = new Vector3(0.6f, 0.6f, 0.6f),
                Script = "default{state_entry(){llSetTimerEvent(1800);}timer(){llDie();}}",
            },
            new Template {
                Name = "ボール",
                EnglishName = "ball",
                Type = PrimType.Sphere,
                Scale = new Vector3(0.5f, 0.5f, 0.5f),
                Script = "default{state_entry(){llTargetOmega(<1,0,0>,1.0,1.0);"
                    + "llSetTimerEvent(1800);}timer(){llDie();}}",
            },
        };

        private readonly string botName;
        private readonly RuntimeStateStore? runtimeState;
        public BuildObject(MyClient mclient, string botName = "2ndbot",
                RuntimeStateStore? runtimeState = null) {
            this.mclient = mclient;
            this.botName = botName;
            this.runtimeState = runtimeState;
            // 30分に1個・同時3個の制限は再起動で緩めない (issue #213)。
            if (runtimeState != null) {
                var now = DateTime.UtcNow;
                foreach (string text in runtimeState.Snapshot().BuildTimesUtc) {
                    if (RuntimeStateStore.ParseUtc(text, now) is DateTime at
                            && (now - at).TotalMinutes <= 30) {
                        this.builtAt.Add(at);
                        if (at > this.lastBuild) this.lastBuild = at;
                    }
                }
            }
        }

        private static float ClampSize(float v) {
            return Math.Max(0.1f, Math.Min(3.0f, v));
        }

        // サンドボックスで1個作る。権限確認から非同期で進む。
        // 着地点 (ランディングポイント) では作れないことがあるため、
        // 巡回地点の座標まで移動してから作る。
        public void BuildInSandbox(Vector3 targetPos) {
            Vector3 pos0 = this.mclient.Self.SimPosition;
            if (Vector3.Distance(pos0, targetPos) <= 5f) {
                this.BuildInSandboxHere();
                return;
            }
            Console.WriteLine("build: moving to sandbox area " + targetPos
                + " from " + pos0);
            this.MoveToTarget(targetPos, DateTime.UtcNow, float.MaxValue, 0);
        }

        // 目的地まで移動する。2秒ごとに位置を見て、到着したら作成へ進む。
        // 引っかかって進めないときはオートパイロットを出し直し、
        // 90秒たっても着かなければあきらめる (固定の待ち時間にしない)。
        private void MoveToTarget(Vector3 targetPos, DateTime startedAt,
                float lastDistance, int stuckCount) {
            uint rx, ry;
            Utils.LongToUInts(this.mclient.Network.CurrentSim.Handle, out rx, out ry);
            this.mclient.Self.AutoPilot(targetPos.X + rx, targetPos.Y + ry, targetPos.Z);
            this.moveTimer = new Timer(_ => {
                try {
                    Vector3 now = this.mclient.Self.SimPosition;
                    float distance = Vector3.Distance(now, targetPos);
                    Console.WriteLine("build: moving pos=" + now
                        + " distance=" + distance.ToString("F1") + "m");
                    if (distance <= 3f) {
                        Console.WriteLine("build: arrived at sandbox area");
                        this.BuildInSandboxHere();
                        return;
                    }
                    if ((DateTime.UtcNow - startedAt).TotalSeconds > 90) {
                        Console.WriteLine("build: move timeout, giving up");
                        return;
                    }
                    // 目的地までの距離が縮んでいなければ引っかかっている。
                    // 歩き出しの遅れがあるので、5回連続 (約10秒) 縮まなかったらあきらめる。
                    if (distance >= lastDistance - 0.1f) {
                        stuckCount++;
                        Console.WriteLine("build: not getting closer (" + stuckCount + ")");
                        if (stuckCount >= 5) {
                            Console.WriteLine("build: stuck too long, giving up");
                            return;
                        }
                    } else {
                        stuckCount = 0;
                    }
                    this.MoveToTarget(targetPos, startedAt, distance, stuckCount);
                } catch (Exception ex) {
                    Console.WriteLine("build: move check failed: " + ex.Message);
                }
            }, null, 2000, Timeout.Infinite);
        }

        // 周囲に残っている自分の作ったものを全部片付ける。
        // 所有者はObjectPropertiesで確認し、自分のものだけゴミ箱へ送る。
        private void CleanupOldCreations(Vector3 pos) {
            try {
                var sim = this.mclient.Network.CurrentSim;
                if (sim == null) return;
                var all = sim.ObjectsPrimitives;
                var prims = all.Values.Where(prim =>
                    prim.ParentID == 0 && prim.Position != Vector3.Zero
                    && Vector3.Distance(prim.Position, pos) <= 10f).ToList();
                Console.WriteLine("build: nearby prims total=" + all.Count
                    + " within10m=" + prims.Count + " at " + pos);
                if (prims.Count == 0) return;
                Console.WriteLine("build: checking " + prims.Count
                    + " nearby prims for old creations");
                var ids = new HashSet<UUID>(prims.ConvertAll(prim => prim.ID));
                EventHandler<ObjectPropertiesEventArgs> handler = null;
                handler = (sender, e) => {
                    try {
                        if (!ids.Contains(e.Properties.ObjectID)) return;
                        Console.WriteLine("build: nearby prim " + e.Properties.ObjectID
                            + " name=" + e.Properties.Name
                            + " owner=" + e.Properties.OwnerID);
                        if (e.Properties.OwnerID == this.mclient.Self.AgentID) {
                            var prim = prims.Find(x => x.ID == e.Properties.ObjectID);
                            if (prim != null) {
                                this.mclient.Inventory.RequestDeRezToInventory(prim.LocalID,
                                    DeRezDestination.TrashFolder, UUID.Zero, UUID.Random());
                                Console.WriteLine("build: cleaned old creation localID=" + prim.LocalID);
                            }
                        }
                    } catch (Exception ex) {
                        Console.WriteLine("build: old creation check failed: " + ex.Message);
                    }
                };
                this.mclient.Objects.ObjectProperties += handler;
                this.mclient.Objects.SelectObjects(sim,
                    prims.ConvertAll(prim => prim.LocalID).ToArray());
                this.watchTimer = new Timer(_ => {
                    this.mclient.Objects.ObjectProperties -= handler;
                }, null, 15000, Timeout.Infinite);
            } catch (Exception ex) {
                Console.WriteLine("build: cleanup old creations failed: " + ex.Message);
            }
        }

        private void BuildInSandboxHere() {
            DateTime now = DateTime.UtcNow;
            this.builtAt.RemoveAll(t => (now - t).TotalMinutes > 30);
            if ((now - this.lastBuild).TotalMinutes < 30) {
                Console.WriteLine("build: cooldown, skip");
                return;
            }
            if (this.builtAt.Count >= 3) {
                Console.WriteLine("build: cap reached (3), skip");
                return;
            }
            var sim = this.mclient.Network.CurrentSim;
            if (sim == null) return;
            Vector3 pos = this.mclient.Self.SimPosition;
            this.CleanupOldCreations(pos);

            // 区画の作成権限を確認してから作る
            EventHandler<ParcelPropertiesEventArgs> handler = null;
            handler = (sender, e) => {
                this.mclient.Parcels.ParcelProperties -= handler;
                try {
                    var parcel = e.Parcel;
                    bool canCreate = (parcel.Flags & ParcelFlags.CreateObjects) != 0;
                    bool canGroup = (parcel.Flags & ParcelFlags.CreateGroupObjects) != 0;
                    Console.WriteLine("build: parcel=" + parcel.Name
                        + " flags=" + parcel.Flags
                        + " createObjects=" + canCreate
                        + " createGroupObjects=" + canGroup
                        + " prims=" + parcel.TotalPrims + "/" + parcel.MaxPrims);
                    if (!canCreate && !canGroup) {
                        Console.WriteLine("build: no build permission here, skip");
                        return;
                    }
                    if (parcel.MaxPrims > 0 && parcel.TotalPrims >= parcel.MaxPrims) {
                        Console.WriteLine("build: parcel prims full, skip");
                        return;
                    }
                    UUID groupId = canCreate ? UUID.Zero : parcel.GroupID;
                    this.CreatePrim(sim, pos, groupId);
                } catch (Exception ex) {
                    Console.WriteLine("build: parcel check failed: " + ex.Message);
                }
            };
            this.mclient.Parcels.ParcelProperties += handler;
            this.mclient.Parcels.RequestParcelProperties(sim, pos.X, pos.Y, pos.X, pos.Y, 0, false);
            Console.WriteLine("build: checking parcel permission at " + pos);
        }

        private void CreatePrim(Simulator sim, Vector3 pos, UUID groupId) {
            var template = Templates[new Random().Next(Templates.Length)];
            var scale = new Vector3(
                ClampSize(template.Scale.X),
                ClampSize(template.Scale.Y),
                ClampSize(template.Scale.Z));
            // 自分の少し前に、毎回少しずらして置く
            // (同じ場所だと前に作ったものと見分けがつかないため)
            var rnd = new Random();
            Vector3 at = pos + new Vector3(
                1.5f + (float)rnd.NextDouble() * 2f,
                -1.5f + (float)rnd.NextDouble() * 3f,
                0.5f);
            var data = new Primitive.ConstructionData {
                PCode = PCode.Prim,
                Material = Material.Wood,
                ProfileCurve = ProfileCurve.Circle,
                PathCurve = PathCurve.Line,
                PathBegin = 0f,
                PathEnd = 1f,
                PathScaleX = 1f,
                PathScaleY = 1f,
                ProfileBegin = 0f,
                ProfileEnd = 1f,
            };
            if (template.Type == PrimType.Box) {
                data.ProfileCurve = ProfileCurve.Square;
            }
            this.CleanupCreated();
            this.lastBuild = DateTime.UtcNow;
            this.builtAt.Add(DateTime.UtcNow);
            if (this.runtimeState != null) {
                var snapshot = this.builtAt
                    .Select(t => RuntimeStateStore.FormatUtc(t)).ToList();
                this.runtimeState.Update(d => d.BuildTimesUtc = snapshot);
            }
            Console.WriteLine("build: creating " + template.Name + " at " + at
                + " scale=" + scale + " temporary");
            // 作られたプリムを見つけて名前・説明・スクリプトを付ける。
            // 見張りはAddPrimの前に登録する (後だとObjectUpdateを取りこぼす)。
            this.WatchForPrim(sim, at, template);
            this.mclient.Objects.AddPrim(sim, data, groupId, at, scale,
                Quaternion.Identity, PrimFlags.Temporary);
        }

        private void WatchForPrim(Simulator sim, Vector3 at, Template template) {
            EventHandler<PrimEventArgs> handler = null;
            handler = (sender, e) => {
                try {
                    var prim = e.Prim;
                    if (prim == null) return;
                    float dist = Vector3.Distance(prim.Position, at);
                    // 診断: 近くに現れたプリムを記録する (自分のものか分かるように)
                    if (dist <= 10f) {
                        Console.WriteLine("build: candidate prim localID=" + prim.LocalID
                            + " owner=" + prim.OwnerID
                            + " self=" + this.mclient.Self.AgentID
                            + " pos=" + prim.Position
                            + " distance=" + dist.ToString("F1") + "m");
                    }
                    // ObjectUpdateではOwnerIDがゼロで来るため所有者では判定しない。
                    // 置いた場所のすぐ近くに現れたプリムを作ったものとする。
                    // 前に作ったものと取り違えないよう、判定は0.6m以内と厳しくする
                    // (作ったプリムは指定位置から0.25m程度ずれて現れる)。
                    if (dist > 0.6f) return;
                    this.mclient.Objects.ObjectUpdate -= handler;
                    Console.WriteLine("build: prim created localID=" + prim.LocalID
                        + " id=" + prim.ID);
                    lock (this.createdLocalIds) { this.createdLocalIds.Add(prim.LocalID); }
                    this.ScheduleCleanup();
                    this.mclient.Objects.SetName(sim, prim.LocalID,
                        this.botName + " " + template.EnglishName + " (temporary)");
                    // 誰でも取ったり編集したりできるようにする
                    var ids = new List<uint> { prim.LocalID };
                    var mask = PermissionMask.Modify | PermissionMask.Copy
                        | PermissionMask.Transfer | PermissionMask.Move;
                    this.mclient.Objects.SetPermissions(sim, ids,
                        PermissionWho.NextOwner, mask, true);
                    this.mclient.Objects.SetPermissions(sim, ids,
                        PermissionWho.Everyone, mask, true);
                    Console.WriteLine("build: permissions set (next owner/everyone modify copy transfer move)");
                    this.mclient.Objects.SetDescription(sim, prim.LocalID,
                        "Made by " + this.botName + " in a sandbox. Will disappear within 30 minutes.");
                    this.EmbedScript(sim, prim, template);
                } catch (Exception ex) {
                    Console.WriteLine("build: watch failed: " + ex.Message);
                }
            };
            this.mclient.Objects.ObjectUpdate += handler;
            // 30秒で見張りをやめる
            this.watchTimer = new Timer(_ => { this.mclient.Objects.ObjectUpdate -= handler; },
                null, 30000, Timeout.Infinite);
        }

        // 作ったものは30分後に自分で片付ける (スクリプトのllDie任せにしない)。
        private void ScheduleCleanup() {
            this.cleanupTimer = new Timer(_ => this.CleanupCreated(),
                null, TimeSpan.FromMinutes(30), Timeout.InfiniteTimeSpan);
        }

        public void CleanupCreated() {
            List<uint> ids;
            lock (this.createdLocalIds) {
                ids = new List<uint>(this.createdLocalIds);
                this.createdLocalIds.Clear();
            }
            foreach (uint id in ids) {
                try {
                    this.mclient.Inventory.RequestDeRezToInventory(id,
                        DeRezDestination.TrashFolder, UUID.Zero, UUID.Random());
                    Console.WriteLine("build: cleaned up prim localID=" + id);
                } catch (Exception ex) {
                    Console.WriteLine("build: cleanup failed: " + ex.Message);
                }
            }
        }

        private async void EmbedScript(Simulator sim, Primitive prim, Template template) {
            try {
                byte[] scriptData = Encoding.UTF8.GetBytes(template.Script);
                InventoryItem item = await this.mclient.Inventory.CreateItemAsync(
                    this.mclient.Inventory.FindFolderForType(AssetType.LSLText),
                    this.botName.ToLower() + "-" + template.EnglishName, "temporary script",
                    AssetType.LSLText, UUID.Random(), InventoryType.LSL,
                    PermissionMask.All);
                if (item == null) {
                    Console.WriteLine("build: script item creation failed");
                    return;
                }
                Console.WriteLine("build: script item created " + item.UUID);
                // まず自分のインベントリへスクリプト本文をアップロードし、
                // それからタスクへコピーする。
                var agent = await this.mclient.Inventory.RequestUpdateScriptAgentInventoryAsync(
                    scriptData, item.UUID, true);
                Console.WriteLine("build: script agent upload success="
                    + agent.Item1 + " status=" + agent.Item2);
                UUID taskItemId = this.mclient.Inventory.CopyScriptToTask(
                    prim.LocalID, item, true);
                Console.WriteLine("build: script copied to task item=" + taskItemId);
                // 診断: コピー直後はタスク内インベントリにまだ現れていない可能性が
                // ある (2026-12-21 サンドボックス初日、最終段が404 NotFoundで6/6失敗)。
                // タスク内インベントリを実際に取得して中身をログに残し、
                // コピーしたアイテムが見つかるまで少し待ってからアップロードする。
                // 見つかったアイテムのUUIDがコピー時の戻り値と違えば、そちらを使う。
                UUID uploadItemId = taskItemId;
                for (int attempt = 1; attempt <= 5; attempt++) {
                    await Task.Delay(2000);
                    try {
                        var taskItems = await this.mclient.Inventory.GetTaskInventoryAsync(
                            prim.ID, prim.LocalID, sim, CancellationToken.None);
                        Console.WriteLine("build: task inventory attempt=" + attempt
                            + " items=" + (taskItems?.Count ?? -1));
                        if (taskItems != null) {
                            foreach (var taskItem in taskItems) {
                                Console.WriteLine("build: task item name=" + taskItem.Name
                                    + " uuid=" + taskItem.UUID
                                    + " type=" + taskItem.GetType().Name);
                            }
                            var found = taskItems.Find(t => t.UUID == taskItemId)
                                ?? taskItems.Find(t => t.Name == item.Name);
                            if (found != null) {
                                uploadItemId = found.UUID;
                                Console.WriteLine("build: task script item found uuid="
                                    + uploadItemId + " attempt=" + attempt);
                                break;
                            }
                        }
                    } catch (Exception ex) {
                        Console.WriteLine("build: task inventory fetch failed attempt="
                            + attempt + ": " + ex.Message);
                    }
                }
                var upload = await this.mclient.Inventory.RequestUpdateScriptTaskAsync(
                    scriptData, uploadItemId, prim.ID, true, true);
                Console.WriteLine("build: script upload success="
                    + upload.Item1 + " status=" + upload.Item2
                    + " running=" + upload.Item3);
                if (!upload.Item1) {
                    // 1回だけ待って再試行する
                    await Task.Delay(5000);
                    upload = await this.mclient.Inventory.RequestUpdateScriptTaskAsync(
                        scriptData, uploadItemId, prim.ID, true, true);
                    Console.WriteLine("build: script upload retry success="
                        + upload.Item1 + " status=" + upload.Item2
                        + " running=" + upload.Item3);
                }
            } catch (Exception ex) {
                Console.WriteLine("build: embed script failed: " + ex.Message);
            }
        }
    }
}
