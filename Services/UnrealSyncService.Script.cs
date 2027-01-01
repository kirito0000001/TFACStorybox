using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using GalExcleTools.Services.Atlas;
using static GalExcleTools.Services.ColorUtility;
using static GalExcleTools.Services.FileSystemUtility;
using static GalExcleTools.Services.TextUtility;
using static GalExcleTools.Services.WorkspacePathUtility;

namespace GalExcleTools.Services;

internal sealed partial class UnrealSyncService
{

    public void WritePythonScript(string scriptPath, string manifestPath)
    {
        var normalizedManifestPath = manifestPath.Replace("\\", "/");
        var script = $$"""
            import json
            import os
            import shutil
            import sys
            import time
            import unreal

            manifest_path = r"{{normalizedManifestPath}}"
            with open(manifest_path, "r", encoding="utf-8-sig") as manifest_file:
                manifest = json.load(manifest_file)

            protocol_version = int(manifest.get("ProtocolVersion", 1))
            progress_path = manifest.get("ProgressPath")
            result_path = manifest.get("ResultPath")
            asset_types_path = manifest.get("AssetTypesPath")
            import_details_path = manifest.get("ImportDetailsPath")
            import_reasons = manifest.get("ImportReasons", {}) or {}
            target_root = manifest.get("TargetRoot", "/Game")
            imports = manifest.get("Imports", [])
            deletes = manifest.get("Deletes", [])
            renames = manifest.get("Renames", []) or []
            tasks = []
            errors = []
            warnings = []
            # 复扫验证的逐项结果。在这里先开好，是因为 write_result 会读它 ——
            # 而 write_result 定义得比填充它的那段早（Python 里读的是调用时的值，没问题，
            # 但先声明一下更清楚）。
            verification = []
            # 参与复扫的改名项（旧包路径 / 新包路径）。**成功、跳过、失败都收进来** ——
            # C# 那边按计划里的改名数核对验证条数，少收一条就会把整次同步判成未完成；
            # 而"旧路径已经不在"这种跳过是不是正常，只有复扫看新路径在不在才判得准。
            renamed_packages = []
            # 这次保存过的资产。清理前要用它刷新资产注册表的依赖图 ——
            # 不然刚改写过的 AllRoad / MusicPlayer 还挂着旧依赖，旧表会被误判成"仍被引用"。
            saved_asset_paths = set()
            imported_count = 0
            deleted_count = 0
            story_table_count = 0
            story_branches_updated = False
            voice_maps_updated = False
            lustration_updated = False
            portraits_updated = False
            # 图集模式下**建好并保存成功**的精灵数。C# 拿它和计划里的格数对账 ——
            # 一只精灵失败就说明立绘数组里会有一格是空引用，不能算同步完成。
            sprites_confirmed = 0
            # write_result 会读这两项；在安装异常钩子之前就必须有值，
            # 否则 PIE 拦截等早期失败会在钩子里抛 NameError，连失败结果都写不出去。
            variables_written = 0
            variables_unchanged = 0
            # 本轮导入/保存的磁盘证据起点（用来识别旧资产冒充本轮成功）。
            script_started_at = time.time()

            def atomic_write_json(path, payload):
                if not path:
                    return
                folder = os.path.dirname(path)
                if folder:
                    os.makedirs(folder, exist_ok=True)
                temporary_path = path + ".tmp"
                with open(temporary_path, "w", encoding="utf-8") as output_file:
                    json.dump(payload, output_file, ensure_ascii=False, indent=2)
                    output_file.flush()
                    os.fsync(output_file.fileno())
                for attempt in range(40):
                    try:
                        os.replace(temporary_path, path)
                        return
                    except PermissionError:
                        if attempt == 39:
                            raise
                        time.sleep(0.05)

            def write_progress(stage, message, percent, completed=0, total=0, detail=""):
                atomic_write_json(progress_path, {
                    "ProtocolVersion": protocol_version,
                    "Stage": stage,
                    "Message": message,
                    "Detail": str(detail or ""),
                    "Percent": float(percent),
                    "Completed": int(completed),
                    "Total": int(total)
                })

            # 逐项循环专用的节流版进度：write_progress 每次都要 fsync + os.replace，
            # 导入 / 删除几百个素材时逐项写盘会白花很多时间，而界面只需要"大概每
            # 0.25 秒动一下"。阶段切换和"最后一项"仍然必写 —— 否则进度条会停在倒数第二格。
            _last_progress_write = 0.0
            _last_progress_stage = ""

            def write_progress_throttled(stage, message, percent, completed=0, total=0, detail=""):
                global _last_progress_write, _last_progress_stage
                now = time.monotonic()
                stage_changed = stage != _last_progress_stage
                finished = total > 0 and completed >= total
                if not stage_changed and not finished and now - _last_progress_write < 0.25:
                    return
                _last_progress_write = now
                _last_progress_stage = stage
                write_progress(stage, message, percent, completed, total, detail)

            def add_warning(message):
                warnings.append(str(message))
                unreal.log_warning(str(message))

            def add_error(message):
                errors.append(str(message))
                unreal.log_error(str(message))

            def save_loaded_asset_with_retry(asset, asset_path):
                last_error = None
                for attempt in range(4):
                    try:
                        if unreal.EditorAssetLibrary.save_loaded_asset(asset, only_if_is_dirty=False):
                            saved_asset_paths.add(str(asset_path).split(".", 1)[0])
                            return True
                        last_error = "save_loaded_asset returned false"
                    except Exception as exc:
                        last_error = str(exc)
                    if attempt < 3:
                        unreal.log_warning("GalExcleTools retrying asset save ({}/4): {}".format(attempt + 2, asset_path))
                        time.sleep(1.0)
                add_error("GalExcleTools failed to save asset {}: {}".format(asset_path, last_error))
                return False

            def save_asset_path_with_retry(asset_path):
                asset = unreal.EditorAssetLibrary.load_asset(asset_path)
                if not asset:
                    add_error("GalExcleTools could not load imported asset for save: {}".format(asset_path))
                    return False
                return save_loaded_asset_with_retry(asset, asset_path)

            def write_result(completed):
                atomic_write_json(result_path, {
                    "ProtocolVersion": protocol_version,
                    "Completed": bool(completed),
                    "Success": bool(completed and not errors),
                    "ImportedCount": imported_count,
                    "DeletedCount": deleted_count,
                    "StoryTableCount": story_table_count,
                    "StoryBranchesUpdated": story_branches_updated,
                    "VoiceMapsUpdated": voice_maps_updated,
                    "LustrationUpdated": lustration_updated,
                    "PortraitsUpdated": portraits_updated,
                    # 图集模式下建好并保存的精灵数。C# 拿它和计划里的格数对账：
                    # 少一只就说明数组里有一格会是空引用，不能判成功。
                    "SpritesConfirmed": sprites_confirmed,
                    # 变量写入的确认数。C# 那边拿它和计划里的请求数对账 ——
                    # "写了几组"必须等于"计划几组"，否则这次同步不能算完整完成。
                    "VariablesWritten": variables_written,
                    "VariablesUnchanged": variables_unchanged,
                    "Errors": errors,
                    "Warnings": warnings,
                    # 执行后复扫的逐项结果。C# 那边拿它判成败 ——
                    # 计数对得上但内容是错的，就是靠这一段拦住的。
                    "Verification": verification
                })

            class SyncBlocked(Exception):
                # 同步被**环境条件**拦住（例如编辑器正在 PIE）。
                # 不是代码故障：不记 "unexpected sync failure"，但结果必须写失败 ——
                # 不写的话 C# 那边会一直等到超时才报"没有结果文件"，比直接说原因糟得多。
                pass

            def editor_is_playing():
                # 编辑器在跑 PIE 吗？
                # 播放中引擎拒绝改/保存资产（UE 日志里刷的是
                # "The Editor is currently in a play mode."），同步必然白跑一遍：
                # 导入任务提交了、资产没落盘、73 张表 load/create 全失败、复扫 23 项全红。
                # 先用 PIE 世界列表判；那个接口取不到时退到编辑器的 game world。
                try:
                    return bool(unreal.EditorLevelLibrary.get_pie_worlds(False))
                except Exception:
                    pass
                try:
                    subsystem = unreal.get_editor_subsystem(unreal.UnrealEditorSubsystem)
                    return subsystem is not None and subsystem.get_game_world() is not None
                except Exception:
                    return False

            def sync_excepthook(exception_type, exception_value, exception_traceback):
                if exception_type is not SyncBlocked:
                    add_error("GalExcleTools unexpected sync failure: {}".format(exception_value))
                try:
                    write_result(False)
                    write_progress("Failed", "Unreal 同步执行失败", 100)
                finally:
                    sys.__excepthook__(exception_type, exception_value, exception_traceback)

            sys.excepthook = sync_excepthook
            write_progress("ReadManifest", "Unreal 已读取同步清单", 60)

            # ⚠️ 编辑器正在 PIE → 直接停，不要往下执行任何一步。
            # 播放中引擎不允许修改/保存资产，继续执行只会产生大量无关失败。
            if editor_is_playing():
                add_error(
                    "编辑器正在运行（PIE）：播放中引擎不允许修改/保存资产。"
                    "请先停止运行再同步。本次同步没有执行任何导入、建表或删除。")
                raise SyncBlocked()

            # ── 素材改名 ────────────────────────────────────────────────
            # **必须排在导入之前**。导入目标就是改名目标（同一个源文件的新名字）：
            # 先改名、再导入，等于"把旧资产挪到新路径，然后把新内容写进去"——
            # 资产的**身份（GUID）不变**，Unreal 里引用它的地方就不受影响。
            # 反过来先导入的话，新路径上已经有资产了，rename 会直接失败。
            #
            # 删除旧资产再导入会新建资产并打断引用，所以这里优先 rename。
            if renames:
                write_progress("RenameAssets", "正在改名（保留引用）", 61)
            for rename_entry in renames:
                rename_source = (rename_entry.get("SourceObjectPath") or "").split(".", 1)[0]
                rename_target = (rename_entry.get("TargetObjectPath") or "").split(".", 1)[0]
                rename_display = rename_entry.get("DisplayName") or rename_source
                if not rename_source or not rename_target:
                    continue
                try:
                    if not unreal.EditorAssetLibrary.does_asset_exist(rename_source):
                        # 旧资产已经不在（比如上一轮就改过了）—— 先别当失败，也别直接走，
                        # 交给复扫判：新路径在 = 上一轮确实改过（Ok），不在 = 真丢了（失败）。
                        unreal.log("GalExcleTools rename skipped, source missing: {}".format(rename_source))
                        renamed_packages.append((rename_display, rename_source, rename_target))
                        continue
                    rename_folder = rename_target.rsplit("/", 1)[0]
                    if not unreal.EditorAssetLibrary.does_directory_exist(rename_folder):
                        unreal.EditorAssetLibrary.make_directory(rename_folder)
                    if not unreal.EditorAssetLibrary.rename_asset(rename_source, rename_target):
                        add_error("GalExcleTools 改名失败：{} -> {}".format(rename_source, rename_target))
                        renamed_packages.append((rename_display, rename_source, rename_target))
                        continue
                    renamed_packages.append((rename_display, rename_source, rename_target))
                    unreal.log("GalExcleTools renamed: {} -> {}".format(rename_source, rename_target))
                except Exception as rename_error:
                    add_error("GalExcleTools 改名失败 {} -> {}：{}".format(rename_source, rename_target, rename_error))
                    renamed_packages.append((rename_display, rename_source, rename_target))

            def asset_path_to_disk_file(asset_path):
                # /Game/A/B.C  →  <工程>/Content/A/B.uasset
                #
                # 删除这件事上有三个口径，并不一致：
                #   - EditorAssetLibrary.delete_asset  内部是 ObjectTools::ForceDeleteObjects，
                #     返回值是"处理了几个对象"，**不代表文件没了**；
                #   - EditorAssetLibrary.does_asset_exist 查的是**资产注册表**；
                #   - 磁盘上的 .uasset 才是最终事实。
                # 所以删除之后要**以磁盘为准**再确认一次。
                try:
                    package = str(asset_path).split(".")[0]
                    if not package.startswith("/Game/"):
                        return ""
                    relative = package[len("/Game/"):]
                    return os.path.join(
                        unreal.Paths.project_content_dir(),
                        relative.replace("/", os.sep) + ".uasset")
                except Exception:
                    return ""

            def asset_file_exists(asset_path):
                disk_file = asset_path_to_disk_file(asset_path)
                if not disk_file:
                    return False
                if os.path.exists(disk_file):
                    return True
                # 关卡包是 .umap；只看 .uasset 会把仍在被关卡引用的资产当成"引用方已删除"。
                return os.path.exists(os.path.splitext(disk_file)[0] + ".umap")

            # 清掉多余的素材：只删磁盘文件，不调 EditorAssetLibrary.delete_asset。
            # delete_asset 走 ObjectTools::ForceDeleteObjects，会全库扫描对象并可能触发引擎崩溃：
            #
            #   · UEditorAssetSubsystem::DeleteAsset 无条件调 ObjectTools::ForceDeleteObjects
            #     （EditorAssetSubsystem.cpp:793-806），后者会 ForceReplaceReferences(nullptr, …)；
            #     那个分支在"不限定搜索范围"时**遍历内存里的全部对象**并逐个 Serialize
            #     （ObjectTools.cpp:1345-1370 → FindReferencersArchive.cpp:57）。
            #   · 内容浏览器里手动删不会崩：它走 FAssetDeleteModel，先算引用，
            #     没引用就直接删（ObjectTools.cpp:3422，bPerformReferenceCheck=False），
            #     根本不做全库扫描。Python 侧没暴露这条轻路径。
            #
            # 【所以这里】查引用 → 删文件 → 由调用方以磁盘复核。
            # find_package_referencers_for_asset 查的是注册表依赖信息，不触发全库序列化；
            # 有引用就不删 —— 只删文件不会像 ForceDelete 那样把引用置空，硬删就是把别人弄坏。
            #
            # 返回值用字符串而不是 bool，因为调用方要区分三种情况：
            #   "deleted" 真删掉了 / "skipped" 有引用、主动跳过 / "absent" 本来就不在 / "failed" 出错。
            # 只有 "failed" 才算这次清理没做到；"skipped" 下次同步会再试，不该判整次同步失败。
            def purge_extra_asset(asset_path):
                if not asset_path:
                    return "absent"
                try:
                    disk_file = asset_path_to_disk_file(asset_path)
                    if not disk_file or not os.path.exists(disk_file):
                        # 文件本来就不在（上一轮删过/被手工删了）：当已完成，不报错。
                        return "absent"

                    try:
                        # load_assets_to_confirm=False：只查注册表，不去加载资产。
                        referencers = unreal.EditorAssetLibrary.find_package_referencers_for_asset(
                            asset_path, False) or []
                    except Exception as exc:
                        add_warning("GalExcleTools 查不到 {} 的引用方（按无引用处理）：{}".format(asset_path, exc))
                        referencers = []

                    if referencers:
                        # 引用方自己可能本轮已经被删掉了（例如图集精灵先于图集贴图删除），
                        # 而注册表里的依赖要等 GC 才消失。因此只认磁盘上还在的引用方。
                        alive_referencers = [
                            str(item) for item in referencers if asset_file_exists(item)]
                        if alive_referencers:
                            add_warning(
                                "GalExcleTools 跳过删除 {}：它还被 {} 个对象引用着（{}）。".format(
                                    asset_path, len(alive_referencers),
                                    "；".join(alive_referencers[:3])))
                            return "skipped"
                        unreal.log(
                            "GalExcleTools referencers already deleted, continue purge: {}".format(asset_path))

                    def try_editor_delete_for_locked_story_table():
                        # 最后再试 Unreal 自己的删除 API。它能处理还 loaded 的包（页签会被关掉），
                        # 但走 ForceDeleteObjects，会做一次全库对象扫描 —— 工程里如果有坏
                        # UFunction，可能把编辑器带崩。只对 ExcelTexts 下的旧剧情表开这个口子；
                        # 其它素材仍然保持"有引用就跳过"的保守策略。
                        if not str(asset_path).startswith(str(target_root) + "/ExcelTexts/"):
                            return False
                        try:
                            if (unreal.EditorAssetLibrary.delete_asset(asset_path) and
                                    not asset_file_exists(asset_path)):
                                unreal.log(
                                    "GalExcleTools deleted locked story table via editor API: {}".format(asset_path))
                                return True
                        except Exception as delete_error:
                            add_warning("GalExcleTools 用编辑器删除 API 删旧表失败 {}：{}".format(
                                asset_path, delete_error))
                        return False

                    try:
                        os.remove(disk_file)
                    except OSError as remove_error:
                        # WinError 32：文件被占用。旧 DataTable 还开着页签时，
                        # 包在内存里，文件句柄就没释放 —— 先卸载再删。
                        if getattr(remove_error, "winerror", None) != 32:
                            raise
                        unloaded = False
                        try:
                            # UE 5.8 的 EditorAssetLibrary 上没有 unload_asset（老版本才有），
                            # 所以先问一句有没有，没有就直接走下面"让编辑器自己删"那条。
                            unload_fn = getattr(unreal.EditorAssetLibrary, "unload_asset", None)
                            loaded_asset = unreal.EditorAssetLibrary.load_asset(asset_path)
                            if unload_fn is not None and loaded_asset:
                                unloaded = bool(unload_fn(loaded_asset))
                                if unloaded:
                                    unreal.SystemLibrary.collect_garbage()
                                    time.sleep(0.2)
                        except Exception as unload_error:
                            add_warning("GalExcleTools 卸载旧资产失败 {}：{}".format(asset_path, unload_error))
                        if not unloaded:
                            if try_editor_delete_for_locked_story_table():
                                return "deleted"
                            # 文件句柄还捏在编辑器手里（页签开着 / 正在预览）：
                            # **不判失败**。清理是收尾动作，卡住它等于让整次同步白跑；
                            # 记成跳过，关掉页签后下一轮同步会再删。
                            add_warning(
                                "GalExcleTools 旧资产被编辑器占用，本次跳过清理（关掉它的页签后重跑会删）：{}"
                                .format(asset_path))
                            return "skipped"
                        try:
                            os.remove(disk_file)
                        except OSError as retry_error:
                            if try_editor_delete_for_locked_story_table():
                                return "deleted"
                            add_error(
                                "GalExcleTools 旧资产卸载后仍删不掉（可能还被编辑器占用）：{}：{}".format(
                                    asset_path, retry_error))
                            return "failed"
                    unreal.log("GalExcleTools purged extra asset file: {}".format(disk_file))
                    return "deleted"
                except Exception as exc:
                    add_error("GalExcleTools failed to purge extra asset {}: {}".format(asset_path, exc))
                return "failed"

            write_progress("PrepareImports", "正在准备素材导入任务", 62)
            task_targets = []
            task_import_reported = []
            task_sound_classes = []
            task_source_files = []
            task_labels = []
            import_details = []
            # 一批交给引擎多少个素材。import_asset_tasks 一次调用内没有逐项进度回调，
            # 分批后每批之间写进度，界面才能看到当前批次与文件名；批次越小越细，
            # 但每批都会多一次编辑器事务，取 16 在可见性与开销之间折中。
            import_batch_size = 16
            has_movie_imports = False

            def write_import_details(include_verification):
                if not import_details_path:
                    return
                verified_ok = {}
                if include_verification:
                    for item in verification:
                        object_path = item.get("ObjectPath") or ""
                        if object_path:
                            verified_ok[object_path] = bool(item.get("Ok"))
                reason_counts = {}
                for item in import_details:
                    package_path = item.get("PackagePath") or ""
                    object_path = (
                        "{}.{}".format(package_path, package_path.rsplit("/", 1)[-1])
                        if package_path else "")
                    item["ObjectPath"] = object_path
                    if include_verification:
                        item["VerifiedOk"] = bool(verified_ok.get(object_path, False))
                    reason = item.get("Reason") or "Unknown"
                    reason_counts[reason] = reason_counts.get(reason, 0) + 1
                payload = {
                    "ProtocolVersion": protocol_version,
                    "GeneratedAt": time.strftime("%Y-%m-%dT%H:%M:%S"),
                    "TotalImports": len(import_details),
                    "Imported": sum(1 for item in import_details if item.get("ImportOk")),
                    "ReasonCounts": reason_counts,
                    "Items": import_details
                }
                if include_verification:
                    payload["Verified"] = sum(
                        1 for item in import_details if item.get("VerifiedOk"))
                atomic_write_json(import_details_path, payload)

            # 资产名的清洗规则，从清单里带过来（见 C# 那边 ImportNameInvalidChars 的注释）。
            # **这边不自己维护一份** —— 两份就会走岔，走岔就是假红。
            # 那个 join：清单给的是字符串，join 字符串正好原样返回；
            # 万一将来改成数组也照样能用。两种形态都收下。
            import_name_invalid_chars = "".join(manifest.get("ImportNameInvalidChars") or "")

            def sanitize_asset_name(value):
                normalized = "".join(
                    "_" if (character.isspace() or character in import_name_invalid_chars) else character
                    for character in value)
                return normalized or "Asset"

            # 视频：源文件固定复制到 Content/Movies（虚幻的固定目录），uasset 导入 /Game/Movies。
            video_extensions = tuple(manifest["VideoExtensions"])
            movies_dir = os.path.join(unreal.Paths.project_content_dir(), "Movies")
            video_source_names = set()

            for group in imports:
                destination = group.get("Destination")
                files = group.get("Files", [])
                if not destination:
                    continue
                group_label = group.get("Label") or destination
                if destination == "/Game/Movies" or destination.startswith("/Game/Movies/"):
                    has_movie_imports = True
                # 这一组的资产导入后要把 SoundClass 设成谁（空 = 不设）。
                group_sound_class = group.get("SoundClass") or ""
                unreal.EditorAssetLibrary.make_directory(destination)
                for filename in files:
                    if not filename or not os.path.exists(filename):
                        missing_name = sanitize_asset_name(
                            os.path.splitext(os.path.basename(filename or ""))[0])
                        missing_package = "{}/{}".format(destination, missing_name)
                        import_details.append({
                            "DisplayName": "导入 {}".format(missing_name),
                            "SourceFile": os.path.basename(filename or ""),
                            "SourcePath": filename or "",
                            "PackagePath": missing_package,
                            "Label": group_label,
                            "Reason": import_reasons.get(missing_package, ""),
                            "ImportOk": False,
                            "Detail": "源文件不存在"
                        })
                        add_error("GalExcleTools missing source file: {}".format(filename))
                        continue
                    import_filename = filename
                    if os.path.splitext(filename)[1].lower() in video_extensions:
                        os.makedirs(movies_dir, exist_ok=True)
                        import_filename = os.path.join(movies_dir, os.path.basename(filename))
                        shutil.copy2(filename, import_filename)
                        video_source_names.add(os.path.basename(filename))
                    asset_name = sanitize_asset_name(os.path.splitext(os.path.basename(import_filename))[0])
                    task = unreal.AssetImportTask()
                    task.set_editor_property("filename", import_filename)
                    task.set_editor_property("destination_path", destination)
                    task.set_editor_property("automated", True)
                    task.set_editor_property("replace_existing", True)
                    # ⚠️ 刻意不设 replace_existing_settings：设了它，重复导入会把资产上的
                    # 设置重置成导入器默认值。同步只更新内容，保留在 Unreal 里调好的参数。
                    try:
                        # 导入阶段不写盘，全部导完之后统一保存（见下面的"一次性保存"）。
                        task.set_editor_property("save", False)
                    except Exception:
                        pass
                    tasks.append(task)
                    # 记下"它应该落到哪个包"：导入完成后要拿它复扫验证，
                    # 而且导入不回填 imported_object_paths 时也要靠它兜底。
                    task_targets.append(("导入 {}".format(asset_name), "{}/{}".format(destination, asset_name)))
                    task_sound_classes.append(group_sound_class)
                    task_source_files.append(filename)
                    task_labels.append(group_label)

            write_progress("PrepareImports", "素材导入任务准备完成", 64, len(tasks), len(tasks))
            target_save_ok = True
            movies_save_ok = True
            if tasks:
                asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
                # ⚠️ 分批把任务交给引擎：import_asset_tasks 一次调用内没有逐项进度回调，
                # 整批调用时界面只能停在"导入中"；拆成小批后每批之间写一次进度，
                # 就能看到当前批次和文件名。每批失败时退回逐个导入，以便定位是哪个文件导致失败。
                for batch_start in range(0, len(tasks), import_batch_size):
                    batch_end = min(batch_start + import_batch_size, len(tasks))
                    batch_tasks = tasks[batch_start:batch_end]
                    batch_first_name = os.path.basename(task_source_files[batch_start])
                    write_progress(
                        "ImportAssets", "正在导入素材",
                        65 + 15.0 * batch_start / len(tasks), batch_start, len(tasks),
                        detail="第 {}-{} 个：{}".format(batch_start + 1, batch_end, batch_first_name))
                    try:
                        asset_tools.import_asset_tasks(batch_tasks)
                    except Exception as exc:
                        add_warning(
                            "GalExcleTools 第 {}-{} 个素材整批导入失败，退回逐个导入：{}".format(
                                batch_start + 1, batch_end, exc))
                        for task in batch_tasks:
                            try:
                                asset_tools.import_asset_tasks([task])
                            except Exception as item_exc:
                                add_error("GalExcleTools failed to import source {}: {}".format(
                                    task.get_editor_property("filename"), item_exc))

                    # 逐项核对这一批的结果：这一步只是"读结果"，不动编辑器，所以再细也不费时间。
                    for task_index in range(batch_start, batch_end):
                        task = tasks[task_index]
                        imported_paths = []
                        import_failure = ""
                        try:
                            imported_paths.extend(task.get_editor_property("imported_object_paths") or [])
                        except Exception as exc:
                            import_failure = "读取导入结果失败：{}".format(exc)
                        if not imported_paths:
                            # 有些导入或引擎版本不回填 imported_object_paths。此时必须看到
                            # **本轮写盘**的证据，不能只看"目标资产存在" —— 旧资产本来就在，
                            # 会把导入失败误判成成功，状态记上后下一轮就永久跳过更新。
                            fallback_package = task_targets[task_index][1]
                            fallback_disk_file = asset_path_to_disk_file(fallback_package)
                            fallback_written = (
                                bool(fallback_disk_file)
                                and os.path.exists(fallback_disk_file)
                                and os.path.getmtime(fallback_disk_file) >= script_started_at - 2.0)
                            if fallback_written:
                                imported_paths = [fallback_package]
                            else:
                                import_failure = "导入未产生资产或未在本轮写盘"
                                add_error(
                                    "GalExcleTools import produced no asset or did not write the target this run: {} -> {}".format(
                                        task.get_editor_property("filename"), fallback_package))
                        if imported_paths:
                            imported_count += 1
                            # 视频资产要指向 Content/Movies 里的裸文件（相对 Content 的路径），
                            # 而不是素材库路径 —— 否则打包后找不到源文件。
                            for imported_path in imported_paths:
                                try:
                                    imported_asset = unreal.EditorAssetLibrary.load_asset(imported_path)
                                    if imported_asset and isinstance(imported_asset, unreal.FileMediaSource):
                                        movie_file_name = os.path.basename(task.get_editor_property("filename"))
                                        # ⚠️ 必须带 "./" 前缀。UFileMediaSource.FilePath 是相对 Content 的路径，
                                        # UE 认的是 "./Movies/xxx.mp4"；写成 "Movies/xxx.mp4" 播放时会打不开。
                                        imported_asset.set_editor_property("file_path", "./Movies/" + movie_file_name)
                                    # 视频音轨：音量分类必须是 BGM，否则游戏里音量级别和 BGM 对不上。
                                    # 分类由清单给（ImportGroup.SoundClassPath），脚本不认目录名。
                                    sound_class_path = task_sound_classes[task_index] if task_index < len(task_sound_classes) else ""
                                    if imported_asset and sound_class_path and isinstance(imported_asset, unreal.SoundWave):
                                        sound_class = unreal.EditorAssetLibrary.load_asset(sound_class_path)
                                        applied = False
                                        if sound_class:
                                            # 属性名在版本间叫法不一，挨个试；这里**不能**用下面那个
                                            # set_first_editor_property —— 它定义在导入段之后，调用会 NameError。
                                            for prop_name in ("sound_class", "SoundClass"):
                                                try:
                                                    imported_asset.set_editor_property(prop_name, sound_class)
                                                    applied = True
                                                    break
                                                except Exception:
                                                    continue
                                        if applied:
                                            unreal.log("GalExcleTools 音轨分类设为 {}：{}".format(sound_class_path, imported_path))
                                        else:
                                            add_warning("GalExcleTools 设置音轨分类失败 {}：{}".format(imported_path, sound_class_path))
                                except Exception as movie_exc:
                                    add_warning("GalExcleTools 设置视频路径失败 {}：{}".format(imported_path, movie_exc))
                        # 导入阶段不逐个保存；写盘统一在全部导入之后做一次。
                        task_import_reported.append(bool(imported_paths))
                        package_path = task_targets[task_index][1]
                        import_details.append({
                            "DisplayName": task_targets[task_index][0],
                            "SourceFile": os.path.basename(task_source_files[task_index]),
                            "SourcePath": task_source_files[task_index],
                            "PackagePath": package_path,
                            "Label": task_labels[task_index],
                            "Reason": import_reasons.get(package_path, ""),
                            "ImportOk": bool(imported_paths),
                            "Detail": import_failure
                        })
                    write_progress(
                        "ImportAssets", "正在导入素材",
                        65 + 15.0 * batch_end / len(tasks), batch_end, len(tasks),
                        detail="已完成 {}/{}".format(batch_end, len(tasks)))
                write_import_details(False)

                # 视频裸文件不做自动清理：增量同步时 manifest 只带"这次要导的"文件，
                # 按它清理会把没变的 MV 文件误删。旧文件留着不影响播放，等全量同步/手工处理。

                # ── 一次性保存 ────────────────────────────────────────────────
                # 「先全部写入，最后再触发保存」：导入阶段只往内存里放，
                # 全部放完之后统一落盘一次。
                #
                # only_if_is_dirty=True 是关键：只写**脏了的**包。
                # 于是这一步的代价跟"这次改了多少"成正比，而不是跟工程多大成正比 ——
                # 没动过的素材一个字节都不会重写。
                #
                # 保存失败**必须报出来**：导入的东西这时还只在内存里，
                # 存不下去就等于没导（关掉编辑器就没了）。
                save_root = manifest.get("TargetRoot") or "/Game"
                write_progress(
                    "ImportAssets", "正在保存素材", 80, len(tasks), len(tasks),
                    detail="保存 {}".format(save_root))
                target_save_ok = False
                try:
                    target_save_ok = bool(unreal.EditorAssetLibrary.save_directory(
                        save_root, only_if_is_dirty=True, recursive=True))
                    if not target_save_ok:
                        add_error("GalExcleTools 统一保存素材失败：{}".format(save_root))
                except Exception as exc:
                    target_save_ok = False
                    add_error("GalExcleTools 统一保存素材时出错：{} —— {}".format(save_root, exc))
                # /Game/Movies 不在 TargetRoot 下，必须单独保存；否则新视频 / 音轨
                # 只存在于内存里，复扫靠注册表看不出来，退出编辑器后就丢了。
                if has_movie_imports:
                    movies_save_ok = False
                    try:
                        movies_save_ok = bool(unreal.EditorAssetLibrary.save_directory(
                            "/Game/Movies", only_if_is_dirty=True, recursive=True))
                        if not movies_save_ok:
                            add_error("GalExcleTools 统一保存视频素材失败：/Game/Movies")
                    except Exception as exc:
                        movies_save_ok = False
                        add_error("GalExcleTools 统一保存视频素材时出错：/Game/Movies —— {}".format(exc))
                write_progress(
                    "ImportAssets",
                    "素材保存完成" if target_save_ok and movies_save_ok else "素材保存存在失败项",
                    81, len(tasks), len(tasks))
            else:
                write_progress("ImportAssets", "本次没有需要导入的素材", 80)

            # ── 视频路径校正（每轮都跑，幂等）────────────────────────────
            # 增量同步不会重导没变的视频，所以"导入时设对"只对**新导的**有效；
            # 已经在库里的老资产要在这里统一纠一次，否则那三个永远打不开。
            # 判据只看 FileMediaSource 的 file_path，和"有没有导入"无关。
            try:
                corrected_movies = 0
                movie_assets = unreal.EditorAssetLibrary.list_assets(
                    "/Game/Movies", recursive=False, include_folder=False)
                for movie_asset_path in movie_assets:
                    movie_asset = unreal.EditorAssetLibrary.load_asset(movie_asset_path)
                    if not isinstance(movie_asset, unreal.FileMediaSource):
                        continue
                    current_path = ""
                    try:
                        current_path = str(movie_asset.get_editor_property("file_path") or "")
                    except Exception:
                        pass
                    extension = os.path.splitext(current_path)[1] or ".mp4"
                    expected_path = "./Movies/" + os.path.basename(movie_asset_path.split(".")[0]) + extension
                    if current_path != expected_path:
                        movie_asset.set_editor_property("file_path", expected_path)
                        corrected_movies += 1
                        unreal.log("GalExcleTools 视频路径修正：{}  {} -> {}".format(
                            movie_asset_path, current_path, expected_path))
                if corrected_movies > 0:
                    unreal.EditorAssetLibrary.save_directory("/Game/Movies", only_if_is_dirty=True, recursive=True)
            except Exception as movie_fix_exc:
                add_warning("GalExcleTools 校正视频路径失败：{}".format(movie_fix_exc))

            def set_first_editor_property(obj, property_names, value):
                for property_name in property_names:
                    try:
                        obj.set_editor_property(property_name, value)
                        return True
                    except Exception:
                        pass
                return False

            def get_first_editor_property(obj, property_names):
                if not obj:
                    return None
                for property_name in property_names:
                    try:
                        return obj.get_editor_property(property_name)
                    except Exception:
                        pass
                return None

            def get_map_value_by_string_key(source_map, key):
                if not source_map:
                    return None
                string_key = str(key)
                try:
                    value = source_map.get(string_key)
                    if value is not None:
                        return value
                except Exception:
                    pass
                try:
                    return source_map[string_key]
                except Exception:
                    pass
                try:
                    for existing_key, existing_value in source_map.items():
                        if str(existing_key) == string_key:
                            return existing_value
                except Exception:
                    pass
                return None

            def load_asset_or_none(asset_path):
                if not asset_path:
                    return None
                try:
                    return unreal.EditorAssetLibrary.load_asset(asset_path)
                except Exception as exc:
                    unreal.log_warning("GalExcleTools failed to load asset reference {}: {}".format(asset_path, exc))
                    return None

            def load_asset_array(asset_paths):
                result = []
                for asset_path in asset_paths or []:
                    result.append(load_asset_or_none(asset_path))
                return result

            def split_asset_object_path(asset_object_path):
                package_path = asset_object_path.split(".")[0]
                asset_name = package_path.rsplit("/", 1)[-1]
                destination_path = package_path.rsplit("/", 1)[0]
                return destination_path, asset_name

            def load_row_struct(row_struct_path):
                if not row_struct_path:
                    return None
                try:
                    row_struct = unreal.load_object(None, row_struct_path)
                    if row_struct:
                        unreal.log("GalExcleTools story row struct ready: {}".format(row_struct_path))
                    else:
                        unreal.log_warning("GalExcleTools story row struct missing: {}".format(row_struct_path))
                    return row_struct
                except Exception as exc:
                    unreal.log_warning("GalExcleTools failed to load story row struct {}: {}".format(row_struct_path, exc))
                    return None

            def create_data_table_asset(table_asset_path, row_struct):
                if not row_struct:
                    return None
                destination_path, asset_name = split_asset_object_path(table_asset_path)
                unreal.EditorAssetLibrary.make_directory(destination_path)
                try:
                    factory = unreal.DataTableFactory()
                    if not set_first_editor_property(factory, ["struct", "row_struct", "Struct", "RowStruct"], row_struct):
                        unreal.log_warning("GalExcleTools could not assign row struct before creating data table: {}".format(table_asset_path))
                    data_table = unreal.AssetToolsHelpers.get_asset_tools().create_asset(
                        asset_name,
                        destination_path,
                        unreal.DataTable,
                        factory)
                    if data_table:
                        unreal.log("GalExcleTools created story data table: {}".format(table_asset_path))
                    return data_table
                except Exception as exc:
                    unreal.log_warning("GalExcleTools failed to create story data table {}: {}".format(table_asset_path, exc))
                    return None

            def ensure_story_data_table(table_asset_path, row_struct_path):
                data_table = unreal.EditorAssetLibrary.load_asset(table_asset_path)
                if data_table:
                    return data_table, load_row_struct(row_struct_path)
                row_struct = load_row_struct(row_struct_path)
                data_table = create_data_table_asset(table_asset_path, row_struct)
                return data_table, row_struct

            story_tables = manifest.get("StoryTables", [])
            total_tables = len(story_tables)
            completed_tables = 0
            legacy_assets_to_delete = []
            write_progress("UpdateTables", "正在更新剧情表", 82, 0, total_tables)
            for story_table in story_tables:
                table_asset_path = story_table.get("TableAsset")
                csv_path = story_table.get("CsvPath")
                row_struct_path = story_table.get("RowStruct")
                if not table_asset_path or not csv_path:
                    add_error("GalExcleTools story table entry is incomplete: {}".format(story_table))
                    continue
                for legacy_asset_path in story_table.get("LegacyTableAssets", []) or []:
                    if legacy_asset_path and legacy_asset_path != table_asset_path and unreal.EditorAssetLibrary.does_asset_exist(legacy_asset_path):
                        legacy_assets_to_delete.append(legacy_asset_path)
                data_table, row_struct = ensure_story_data_table(table_asset_path, row_struct_path)
                if data_table:
                    try:
                        ok = unreal.DataTableFunctionLibrary.fill_data_table_from_csv_file(data_table, csv_path, row_struct)
                    except TypeError:
                        ok = unreal.DataTableFunctionLibrary.fill_data_table_from_csv_file(data_table, csv_path)
                    if ok:
                        if save_loaded_asset_with_retry(data_table, table_asset_path):
                            unreal.log("GalExcleTools updated story data table: {}".format(table_asset_path))
                            story_table_count += 1
                    else:
                        add_error("GalExcleTools failed to update story data table: {}".format(table_asset_path))
                else:
                    add_error("GalExcleTools could not create or load story data table: {}".format(table_asset_path))
                completed_tables += 1
                write_progress("UpdateTables", "正在更新剧情表", 82 + (8.0 * completed_tables / max(total_tables, 1)), completed_tables, total_tables)

            def normalize_data_table_path(value):
                text = str(value or "")
                if "'" in text:
                    parts = text.split("'")
                    if len(parts) >= 2:
                        text = parts[1]
                return text.strip('"').split(".")[0]

            def data_table_reference(asset_path):
                return "/Script/Engine.DataTable'{}'".format(asset_path)

            def escape_unreal_string(value):
                return str(value or "").replace("\\", "\\\\").replace('"', '\\"')

            def build_story_branch_value(routes):
                entries = []
                for route in routes:
                    target_table = escape_unreal_string(route.get("TargetTable"))
                    option_key = escape_unreal_string(route.get("OptionKey"))
                    if route.get("RequiresChoiceCondition"):
                        entries.append(
                            '(TargetStory="{}",Judjes=((PropName="StoryJudge",JudjeType=Equal,TargetValue="{}")),ConditionType=All,CompleteCount=0)'.format(
                                data_table_reference(target_table),
                                option_key))
                    else:
                        entries.append(
                            '(TargetStory="{}",Judjes=(),ConditionType=All,CompleteCount=0)'.format(
                                data_table_reference(target_table)))
                return "(StoryOnSetMaps=({}))".format(",".join(entries)) if entries else "(StoryOnSetMaps=)"

            def find_manager_row(rows, manager_row):
                for row in rows:
                    if str(row.get("Name", "")).lower() == str(manager_row).lower():
                        return row
                row = dict(Name=manager_row, StoryOnSetTables=dict())
                rows.append(row)
                return row

            def collect_route_texts(value):
                # 把一个单元格的值里所有文本抠出来，**不管它被包成什么形状**。
                #
                # 为什么不能直接 str(value) 再数字符串：
                # export_data_table_to_json_string 给回来的是**结构化 JSON**，
                # 那个结构字段在 Python 里是个 dict（或是 dict 的 list），
                # str() 出来是 {'StoryOnSetMaps': [...]} 这种 repr ——
                # 用的是单引号加冒号，跟写进去的 Unreal 文本格式（TargetStory="..."）
                # **长得完全不一样**，于是数出来永远是 0。
                #
                # ⚠️ 这段刻意用 # 注释而不是 Python 的文档字符串：
                # 三引号独占一行时，会被 C# 原始字符串当成**结束标记**，
                # 下面整段就变成 C# 代码了 —— 编译必炸。
                texts = []
                if isinstance(value, str):
                    texts.append(value)
                elif isinstance(value, dict):
                    for key, item in value.items():
                        # ⚠️ 键也要收。
                        #
                        # 复扫要数的 "TargetStory" 是 JSON 里的**键名**，不是值：
                        #     {"TargetStory": "...", "Judjes": [...], "CompleteType": ...}
                        # 只收值的话它永远不会出现在文本里，计数会一直是 0。
                        texts.append(str(key))
                        texts.extend(collect_route_texts(item))
                elif isinstance(value, (list, tuple)):
                    for item in value:
                        texts.extend(collect_route_texts(item))
                elif value is not None:
                    texts.append(str(value))
                return texts

            def verify_story_branches(data_table, sources, managed_table_root=None, managed_tables=None):
                try:
                    rows = json.loads(unreal.DataTableFunctionLibrary.export_data_table_to_json_string(data_table))
                except Exception as exc:
                    add_error("GalExcleTools could not export AllRoad for verification: {}".format(exc))
                    return False
                for source in sources:
                    manager_row = find_manager_row(rows, source.get("ManagerRow"))
                    story_map = manager_row.get("StoryOnSetTables") or {}
                    source_path = normalize_data_table_path(source.get("SourceTable"))
                    matched_value = None
                    for existing_key, existing_value in story_map.items():
                        if normalize_data_table_path(existing_key) == source_path:
                            matched_value = existing_value
                            break
                    if matched_value is None:
                        add_error("GalExcleTools AllRoad verification missed source table: {}".format(source_path))
                        return False
                    # 把值里所有文本摊平了再数。**两种形状都认**：
                    # 结构化 JSON（dict/list）和 Unreal 文本（字符串）——
                    # 前者是 export 给回来的真身，后者是脚本自己写进去的样子。
                    matched_text = " ".join(collect_route_texts(matched_value))
                    routes = source.get("Routes", [])
                    expected_route_count = len(routes)
                    # ⚠️ 数裸词 TargetStory —— 一种写法覆盖全部三种形状：
                    #   JSON 的键名        → TargetStory
                    #   Unreal 的文本格式  → TargetStory="..."
                    #   摊平之后的拼接文本 → TargetStory（前后是空格）
                    actual_route_count = matched_text.count("TargetStory")
                    if actual_route_count != expected_route_count:
                        add_error("GalExcleTools AllRoad route count mismatch for {}: expected={} actual={} 实际值：{}".format(
                            source_path, expected_route_count, actual_route_count, matched_text[:200]))
                        return False
                    for route in routes:
                        target_path = normalize_data_table_path(route.get("TargetTable"))
                        option_key = str(route.get("OptionKey") or "")
                        has_expected_condition = (not route.get("RequiresChoiceCondition") or
                                                  option_key in matched_text)
                        if target_path not in matched_text or not has_expected_condition:
                            add_error("GalExcleTools AllRoad verification missed route {} -> {} 实际值：{}".format(
                                option_key, target_path, matched_text[:200]))
                            return False
                if managed_table_root and managed_tables is not None:
                    managed_prefix = managed_table_root.lower().rstrip("/") + "/"
                    for row in rows:
                        story_map = row.get("StoryOnSetTables") or {}
                        for existing_key in story_map:
                            existing_path = normalize_data_table_path(existing_key).lower()
                            if existing_path.startswith(managed_prefix) and existing_path not in managed_tables:
                                add_error("GalExcleTools AllRoad 仍残留指向已删除章节表的条目：{}".format(existing_path))
                                return False
                return True

            story_branch_info = manifest.get("StoryBranches", {})
            if story_branch_info.get("ShouldUpdate"):
                write_progress("UpdateStoryBranches", "正在更新剧情选项分支", 90)
                all_road_path = story_branch_info.get("DataTable")
                sources = story_branch_info.get("Sources", [])
                all_road = unreal.EditorAssetLibrary.load_asset(all_road_path) if all_road_path else None
                if not all_road:
                    add_error("GalExcleTools could not load AllRoad data table: {}".format(all_road_path))
                else:
                    try:
                        rows = json.loads(unreal.DataTableFunctionLibrary.export_data_table_to_json_string(all_road))

                        # 先按 manager 行把**本次要写的来源**归好组。
                        expected_by_manager = {}
                        for source in sources:
                            manager_name = str(source.get("ManagerRow") or "")
                            expected_by_manager.setdefault(manager_name, []).append(source)

                        # 托管章节表根与当前仍存在的全部表资产。
                        # 指向已不在当前计划内的 ExcelTexts 表（删章节 / 改名 / 分类变化）的旧条目
                        # 在所有 manager 行里清掉；仍指向当前表的条目（例如 Custom 节的手工配置）保留。
                        managed_table_root = normalize_data_table_path(
                            story_branch_info.get("ManagedTableRoot") or "{}/ExcelTexts/".format(target_root)).lower()
                        managed_tables = {
                            normalize_data_table_path(path).lower()
                            for path in (story_branch_info.get("ManagedTableAssets") or [])
                            if str(path or "").strip()
                        }
                        managed_table_prefix = managed_table_root.rstrip("/") + "/"
                        for row in rows:
                            story_map = row.get("StoryOnSetTables") or {}
                            if not story_map:
                                continue
                            cleaned_story_map = {}
                            for key, value in story_map.items():
                                key_path = normalize_data_table_path(key).lower()
                                if key_path.startswith(managed_table_prefix) and key_path not in managed_tables:
                                    continue
                                cleaned_story_map[key] = value
                            row["StoryOnSetTables"] = cleaned_story_map

                        # MainStory 下的条目由预期的来源整体重建（保持上次同步的顺序语义）。
                        managed_story_root = normalize_data_table_path(
                            "{}/ExcelTexts/MainStory".format(target_root))

                        for manager_name, manager_sources in expected_by_manager.items():
                            manager_row = find_manager_row(rows, manager_name)
                            existing_map = manager_row.get("StoryOnSetTables") or {}

                            # ⚠️ 重建，不是逐条替换。
                            #
                            # 重建的两条边界：
                            # 1. 只清**落在工具箱的章节表目录里**的旧条目 ——
                            #    指向别处的条目不是工具箱放的，一律原样留着；
                            # 2. 新条目的顺序跟着本次的 sources 走，
                            #    不再有"追加到最后"这回事。
                            rebuilt_story_map = {
                                key: value
                                for key, value in existing_map.items()
                                if not normalize_data_table_path(key).startswith(managed_story_root)
                            }
                            for source in manager_sources:
                                rebuilt_story_map[data_table_reference(source.get("SourceTable"))] = \
                                    build_story_branch_value(source.get("Routes", []))
                            manager_row["StoryOnSetTables"] = rebuilt_story_map

                        updated_json = json.dumps(rows, ensure_ascii=False)
                        ok = unreal.DataTableFunctionLibrary.fill_data_table_from_json_string(all_road, updated_json)
                        if not ok:
                            add_error("GalExcleTools failed to update AllRoad from merged branch JSON")
                        elif verify_story_branches(
                                all_road, sources, managed_table_root, managed_tables) and save_loaded_asset_with_retry(
                                    all_road, all_road_path):
                            reloaded_all_road = unreal.EditorAssetLibrary.load_asset(all_road_path)
                            story_branches_updated = bool(
                                reloaded_all_road and verify_story_branches(
                                    reloaded_all_road, sources, managed_table_root, managed_tables))
                            if story_branches_updated:
                                unreal.log("GalExcleTools updated and verified AllRoad story branches")
                    except Exception as exc:
                        add_error("GalExcleTools failed to update AllRoad story branches: {}".format(exc))

            def get_object_path(asset):
                if not asset:
                    return ""
                try:
                    return str(asset.get_path_name())
                except Exception:
                    return str(asset)

            def get_map_value_by_object_path(source_map, object_path):
                if not source_map:
                    return None
                normalized_path = str(object_path).split(".")[0]
                try:
                    for existing_key, existing_value in source_map.items():
                        if get_object_path(existing_key).split(".")[0] == normalized_path:
                            return existing_value
                except Exception:
                    pass
                return None

            def verify_voice_map(source_map, entries, managed_table_root):
                expected_paths = set(str(entry.get("TableAsset", "")).split(".")[0] for entry in entries)
                try:
                    managed_paths = set(
                        get_object_path(key).split(".")[0]
                        for key in source_map.keys()
                        if get_object_path(key).startswith(managed_table_root))
                except Exception:
                    return False
                if managed_paths != expected_paths:
                    return False
                for entry in entries:
                    table_asset_path = entry.get("TableAsset")
                    table_voices = get_map_value_by_object_path(source_map, table_asset_path)
                    actual_waves = get_first_editor_property(table_voices, ["TableWaves", "table_waves"])
                    expected_waves = entry.get("Waves", []) or []
                    if actual_waves is None or len(actual_waves) != len(expected_waves):
                        return False
                    for actual_wave, expected_wave in zip(actual_waves, expected_waves):
                        if not expected_wave:
                            if actual_wave:
                                return False
                        elif get_object_path(actual_wave).split(".")[0] != str(expected_wave).split(".")[0]:
                            return False
                return True

            # 两个槽位成对写：主语言 → VoiceMaps，次级语言 → VoiceSubMaps。
            # 语种和槽位的对应由 C# 侧定死（语种列表第一个 / 第二个），脚本只按清单写，
            # 不自己猜语言。只有一个语种时 SubEntries 是空数组 —— 这里会把次槽清空，
            # 而不是复制一份主语言。
            voice_map_info = manifest.get("VoiceMap", {})
            should_update_voice_maps = voice_map_info.get("ShouldUpdate", False)
            write_progress("UpdateVoiceMaps", "正在更新剧情语音映射", 91)
            if should_update_voice_maps:
                blueprint_asset_path = voice_map_info.get("BlueprintAsset")
                managed_table_root = voice_map_info.get("ManagedTableRoot", target_root + "/ExcelTexts/")
                blueprint_asset = unreal.EditorAssetLibrary.load_asset(blueprint_asset_path) if blueprint_asset_path else None
                generated_class = None
                if blueprint_asset_path:
                    try:
                        generated_class = unreal.EditorAssetLibrary.load_blueprint_class(blueprint_asset_path.split(".")[0])
                    except Exception:
                        generated_class = None
                if generated_class is None and blueprint_asset is not None:
                    try:
                        generated_class = blueprint_asset.generated_class()
                    except Exception:
                        generated_class = None
                class_default_object = unreal.get_default_object(generated_class) if generated_class else None

                def apply_voice_map(map_property, voice_map_entries):
                    # 写一个 map：保留托管目录之外的工程自有表 → 逐表灌 TableWaves →
                    # 保存 → 回读校验。**两个 map 各跑一遍**，所以这里的清理和校验
                    # 都不能依赖"另一个 map 已经写过了"。
                    existing_voice_map = get_first_editor_property(
                        class_default_object, [map_property, map_property.lower()]) or {}
                    merged_voice_map = {}
                    try:
                        for existing_table, existing_value in existing_voice_map.items():
                            if not get_object_path(existing_table).startswith(managed_table_root):
                                merged_voice_map[existing_table] = existing_value
                    except Exception as exc:
                        add_error("GalExcleTools could not read existing MusicPlayer {}: {}".format(map_property, exc))
                        return False

                    valid = not errors
                    for entry in voice_map_entries:
                        table_asset_path = entry.get("TableAsset")
                        data_table = unreal.EditorAssetLibrary.load_asset(table_asset_path) if table_asset_path else None
                        if not data_table:
                            add_error("GalExcleTools could not load voice DataTable: {}".format(table_asset_path))
                            valid = False
                            continue
                        loaded_waves = []
                        for wave_path in entry.get("Waves", []) or []:
                            if not wave_path:
                                loaded_waves.append(None)
                                continue
                            wave_asset = unreal.EditorAssetLibrary.load_asset(wave_path)
                            if not wave_asset:
                                add_error("GalExcleTools could not load voice SoundWave: {}".format(wave_path))
                                valid = False
                            loaded_waves.append(wave_asset)
                        table_voices = unreal.TableVoices()
                        if not set_first_editor_property(table_voices, ["TableWaves", "table_waves"], loaded_waves):
                            add_error("GalExcleTools could not set TableVoices.TableWaves for {}".format(table_asset_path))
                            valid = False
                        merged_voice_map[data_table] = table_voices

                    if not valid:
                        return False

                    try:
                        class_default_object.modify()
                    except Exception:
                        pass
                    if not set_first_editor_property(
                            class_default_object, [map_property, map_property.lower()], merged_voice_map):
                        add_error("GalExcleTools could not set MusicPlayer voice-map property '{}'".format(map_property))
                        return False
                    if not save_loaded_asset_with_retry(blueprint_asset, blueprint_asset_path):
                        return False
                    saved_voice_map = get_first_editor_property(
                        class_default_object, [map_property, map_property.lower()]) or {}
                    if not verify_voice_map(saved_voice_map, voice_map_entries, managed_table_root):
                        add_error("GalExcleTools MusicPlayer {} verification failed after save: {}".format(
                            map_property, blueprint_asset_path))
                        return False
                    unreal.log("GalExcleTools updated MusicPlayer {}: tables={} waves={}".format(
                        map_property,
                        len(voice_map_entries),
                        sum(int(entry.get("AssignedCount", 0)) for entry in voice_map_entries)))
                    return True

                if not blueprint_asset or not class_default_object:
                    add_error("GalExcleTools could not load MusicPlayer blueprint defaults: {}".format(blueprint_asset_path))
                else:
                    primary_ok = apply_voice_map(
                        voice_map_info.get("MapProperty", "VoiceMaps"),
                        voice_map_info.get("Entries", []) or [])
                    sub_property = voice_map_info.get("SubMapProperty") or ""
                    sub_ok = True
                    if sub_property:
                        sub_ok = apply_voice_map(sub_property, voice_map_info.get("SubEntries", []) or [])
                    voice_maps_updated = primary_ok and sub_ok

            # ── 变量列表写入 ────────────────────────────────────────────
            # 背景图 / BGM / 环境音改成**直接写变量列表**，不再走 ExcelTexts 的索引表。
            # 两条路线由 C# 侧决定（UnrealVariableWriteRoute）：
            #   CdoProperty      —— C++ 声明的 UPROPERTY，写蓝图子类的 CDO；Python 直接能做，
            #                       手法和上面 VoiceMaps 那段一致（那条已经跑通）。
            #   BlueprintDefault —— 蓝图自建的变量，必须写 FBPVariableDescription::DefaultValue。
            #                       脚本层做不可靠（蓝图下次编译会把 CDO 改动盖回去），
            #                       所以调 GALLibrary 里那个 C++ 写入器。
            # 脚本内的百分比要**单调递增**：界面把它当执行段的子进度用，
            # 往回走会让进度条倒退。当前顺序：
            #   变量 92 → 立绘 93 → 小预览 94 → 资产类型 96 → 删除 97-98 → 复扫 99 → 100
            write_progress("UpdateVariables", "正在写入素材变量列表", 92)
            variable_requests = manifest.get("Variables", []) or []
            for variable_request in variable_requests:
                variable_asset_path = variable_request.get("TargetAssetPath") or ""
                variable_name = variable_request.get("VariableName") or ""
                variable_route = variable_request.get("Route") or ""
                if not variable_asset_path or not variable_name:
                    # 清单里缺字段是 C# 侧计划的 bug，不能静默跳过 ——
                    # 跳过会让"写入数对不上"变成一条没有上下文的失败。
                    add_error("GalExcleTools 变量写入：请求缺少目标资产或变量名 {}".format(variable_request))
                    continue

                if variable_route == "BlueprintDefault":
                    variable_writer = getattr(unreal, "GALLBlueprintVariableWriter", None)
                    if variable_writer is None:
                        add_error("GalExcleTools 找不到 GALLBlueprintVariableWriter，无法写蓝图变量 {}（确认 GALLibrary 插件已编译）".format(variable_name))
                        continue
                    try:
                        writer_result = variable_writer.ensure_blueprint_variable_default(
                            variable_asset_path,
                            variable_name,
                            variable_request.get("ExportText") or "")
                    except Exception as exc:
                        add_error("GalExcleTools 写蓝图变量 {} 失败：{}".format(variable_name, exc))
                        continue
                    # C++ 写入器返回 JSON：ok / changed / verifiedOnDisk / warning。
                    # 改过的变量必须 verifiedOnDisk=True 才算确认；只 `ok` 不够。
                    try:
                        writer_json = json.loads(str(writer_result))
                    except (TypeError, ValueError):
                        writer_json = None
                    if not isinstance(writer_json, dict) or writer_json.get("ok") is not True:
                        add_error("GalExcleTools 写蓝图变量 {} 返回失败：{}".format(variable_name, writer_result))
                        continue

                    writer_changed = writer_json.get("changed") is True
                    writer_verified = writer_json.get("verifiedOnDisk") is True
                    writer_warning = str(writer_json.get("warning") or "")
                    if writer_warning:
                        add_warning("GalExcleTools 变量 {}：{}".format(variable_name, writer_warning))
                    if writer_changed and not writer_verified:
                        add_error("GalExcleTools 写蓝图变量 {} 未通过落盘校验：{}".format(
                            variable_name, writer_warning or writer_result))
                        continue
                    if writer_changed:
                        variables_written += 1
                    else:
                        variables_unchanged += 1
                    unreal.log("GalExcleTools 变量 {}：{}".format(variable_name, writer_result))
                    continue

                variable_asset = unreal.EditorAssetLibrary.load_asset(variable_asset_path)
                variable_class = None
                try:
                    variable_class = unreal.EditorAssetLibrary.load_blueprint_class(variable_asset_path.split(".")[0])
                except Exception:
                    variable_class = None
                if variable_class is None and variable_asset is not None:
                    try:
                        variable_class = variable_asset.generated_class()
                    except Exception:
                        variable_class = None
                variable_cdo = unreal.get_default_object(variable_class) if variable_class else None
                if not variable_asset or not variable_cdo:
                    add_error("GalExcleTools 变量写入：载入蓝图失败 {}".format(variable_asset_path))
                    continue

                variable_kind = variable_request.get("Kind") or ""
                if variable_kind == "AssetList":
                    loaded_assets = []
                    list_valid = True
                    for asset_object_path in variable_request.get("AssetObjectPaths", []) or []:
                        loaded_asset = unreal.EditorAssetLibrary.load_asset(asset_object_path)
                        if not loaded_asset:
                            add_error("GalExcleTools 变量写入：找不到资产 {}".format(asset_object_path))
                            list_valid = False
                        loaded_assets.append(loaded_asset)
                    if not list_valid:
                        continue
                    new_variable_value = loaded_assets
                elif variable_kind == "FloatList":
                    new_variable_value = [float(number) for number in (variable_request.get("Numbers", []) or [])]
                else:
                    add_error("GalExcleTools 变量写入：不认识的载荷类型 {}".format(variable_kind))
                    continue

                try:
                    variable_cdo.modify()
                except Exception:
                    pass
                if not set_first_editor_property(variable_cdo, [variable_name, variable_name.lower()], new_variable_value):
                    add_error("GalExcleTools 变量写入：设置 {} 失败（{}）".format(variable_name, variable_asset_path))
                    continue
                if save_loaded_asset_with_retry(variable_asset, variable_asset_path):
                    variables_written += 1
                    unreal.log("GalExcleTools 变量 {} 已写入 {}".format(variable_name, variable_asset_path))
                else:
                    add_error("GalExcleTools 变量写入：保存失败 {}".format(variable_asset_path))
            unreal.log("GalExcleTools 变量写入完成：写入 {} 项，未变 {} 项".format(variables_written, variables_unchanged))

            def build_lustration_struct(row, existing_item=None):
                # Keep Unreal-side Vfx data intact. The tool owns imported texture
                # layers, but VFX materials are configured manually in the data asset.
                item = existing_item if existing_item is not None else unreal.LustrationStruct()
                color = row.get("Color") or {}
                linear_color = unreal.LinearColor(
                    float(color.get("R", 0.0)),
                    float(color.get("G", 0.0)),
                    float(color.get("B", 0.0)),
                    float(color.get("A", 1.0)))
                set_first_editor_property(item, ["Name", "name"], row.get("Name", ""))
                set_first_editor_property(item, ["Color", "color"], linear_color)
                set_first_editor_property(item, ["Cloth", "cloth"], load_asset_array(row.get("Cloth", [])))
                set_first_editor_property(item, ["Face", "face"], load_asset_array(row.get("Face", [])))
                set_first_editor_property(item, ["Adorn", "adorn"], load_asset_array(row.get("Adorn", [])))
                return item

            # ── 图集精灵 ─────────────────────────────────────────────
            # 清单里的 LustrationAtlas 只在**真打过图集**时才有内容。
            # 必须在 UpdateLustration 之前跑：立绘行里存的是精灵路径，
            # 精灵还没建出来时 load_asset 拿到的是 None，写进数据资产就是空引用。
            def set_sprite_property(target, candidates, value, label):
                # 属性名别赌。Paper2D 这几个字段在版本之间叫法变过
                # （trimmed_in_source_image / b_trimmed_in_source_image），
                # 挨个试，全都不存在才记一条警告 —— 不拦路，但要说出来。
                for candidate in candidates:
                    try:
                        target.set_editor_property(candidate, value)
                        return True
                    except Exception:
                        continue
                add_warning("GalExcleTools 精灵属性 {} 写不进去（{}，试过：{}）".format(
                    label, target.get_path_name(), ", ".join(candidates)))
                return False

            # 图集精灵的类。裁边之后要靠它记「内容在画布里的归一化矩形」，
            # 没重编译 GALLibrary 时这个类不存在 —— 那种情况下面会警告并退回普通精灵。
            gal_sprite_class = getattr(unreal, "GALPaperSprite", None)

            def ensure_paper_sprite(sprite_name, folder):
                # 已存在就复用：重复同步时精灵名不变，重建一只只会白丢原来的引用。
                path = folder + "/" + sprite_name
                if unreal.EditorAssetLibrary.does_asset_exist(path):
                    existing = unreal.load_asset(path)
                    if gal_sprite_class is not None and isinstance(existing, gal_sprite_class):
                        return existing
                    if gal_sprite_class is None:
                        # 插件没重编译：普通精灵还能显示，但摆不回原位置（没有 atlas_rect）。
                        add_warning(
                            "GalExcleTools 找不到 GALPaperSprite（GALLibrary 未重编译？）："
                            "本次按普通精灵写入，图集位置无法还原。")
                        return existing
                    # 旧版本建的是普通 UPaperSprite：它没有 atlas_rect，直接复用会一直缺数据。
                    # 精灵是派生资产，删掉重建是安全的（素材本体不动）。
                    unreal.EditorAssetLibrary.delete_loaded_asset(existing)
                    if unreal.EditorAssetLibrary.does_asset_exist(path):
                        # 删不掉通常是还被数据资产引用着（上一次同步留下的引用）。
                        # 抛给调用方统一报错，别在这儿返回 None 让上层再猜一次。
                        raise RuntimeError(
                            "旧精灵删不掉（可能仍被数据资产引用）：{}。"
                            "请重跑一次同步，或手动删除该目录下的 Frames 后重试。".format(path))
                asset_tools = unreal.AssetToolsHelpers.get_asset_tools()
                sprite_class = gal_sprite_class or unreal.PaperSprite
                return asset_tools.create_asset(
                    sprite_name, folder, sprite_class, unreal.PaperSpriteFactory())

            def apply_lustration_atlas():
                global sprites_confirmed
                groups = (manifest.get("LustrationAtlas") or {}).get("Groups") or []
                if not groups:
                    return
                write_progress("LustrationAtlas", "正在按图集生成精灵", 92)
                for entry in groups:
                    atlas_name = entry.get("AtlasName") or ""
                    atlas_path = entry.get("AtlasObjectPath") or ""
                    folder = entry.get("SpriteFolder") or ""
                    frames = entry.get("Frames") or []
                    texture = unreal.EditorAssetLibrary.load_asset(atlas_path) if atlas_path else None
                    if not texture:
                        add_error("GalExcleTools 图集贴图在引擎里找不到：{}".format(atlas_path or atlas_name))
                        continue
                    # 尺寸优先用清单里带的（打包器自己写进帧表的，最准）。
                    # UE 5.8 的 Texture2D 上没有 imported_size 这个反射属性，
                    # get_editor_property 会直接抛；退一步问 blueprint_get_size，
                    # 再不行就先跳过 source_texture_dimension（它只是精灵的缩放提示，
                    # 不影响取图区域和位置）。
                    texture_width = int(entry.get("AtlasWidth") or 0)
                    texture_height = int(entry.get("AtlasHeight") or 0)
                    if texture_width <= 0 or texture_height <= 0:
                        try:
                            texture_width = int(texture.blueprint_get_size_x())
                            texture_height = int(texture.blueprint_get_size_y())
                        except Exception:
                            texture_width = 0
                            texture_height = 0
                        if texture_width <= 0 or texture_height <= 0:
                            add_warning(
                                "GalExcleTools 图集贴图尺寸未知：{}（精灵会缺 source_texture_dimension，不影响显示）"
                                .format(atlas_path))
                    for frame in frames:
                        sprite_name = frame.get("Name") or ""
                        sprite_path = frame.get("SpriteObjectPath") or ""
                        rect = frame.get("Rect") or {}
                        if not sprite_name or not sprite_path:
                            add_error("GalExcleTools 图集帧缺少精灵名或路径（{}）".format(atlas_name))
                            continue
                        try:
                            sprite = ensure_paper_sprite(sprite_name, folder)
                        except Exception as exc:
                            add_error("GalExcleTools 精灵创建失败：{} —— {}".format(sprite_path, exc))
                            continue
                        if not sprite:
                            add_error("GalExcleTools 精灵创建失败：{}".format(sprite_path))
                            continue
                        try:
                            # 顺序有讲究：先把贴图指过去、再写区域。
                            # 反过来的话那次 source_texture 赋值会因为区域还是 0
                            # 而被当成"新精灵"，把区域重置成整张贴图。
                            sprite.set_editor_property("source_texture", texture)
                            sprite.set_editor_property("source_uv", unreal.Vector2D(
                                float(rect.get("X", 0)), float(rect.get("Y", 0))))
                            sprite.set_editor_property("source_dimension", unreal.Vector2D(
                                float(rect.get("W", 0)), float(rect.get("H", 0))))
                        except Exception as exc:
                            add_error("GalExcleTools 精灵取图区域写不进去：{} —— {}".format(sprite_path, exc))
                            continue
                        # 下面这几项只在编辑器数据里，写一次就会触发重建（几何 / 包围盒 / 锚点），
                        # 并在结束时把值烘进 BakedSource* —— 打包后 GetSlateAtlasData 读的就是那份。
                        # 贴图尺寸未知时跳过这一项：它只是"缩放提示"，不影响取图区域。
                        if texture_width > 0 and texture_height > 0:
                            set_sprite_property(
                                sprite, ["source_texture_dimension"],
                                unreal.Vector2D(float(texture_width), float(texture_height)),
                                "source_texture_dimension")
                        # 裁剪信息必须一起写：图集默认会裁掉透明边，只给矩形的话每一格
                        # 都会被贴到画布左上角，整组立绘的位置会跳。
                        sprite_source_size = frame.get("SpriteSourceSize") or rect
                        source_size = frame.get("SourceSize") or rect
                        set_sprite_property(
                            sprite, ["trimmed_in_source_image", "b_trimmed_in_source_image"],
                            bool(frame.get("Trimmed")), "trimmed")
                        set_sprite_property(
                            sprite, ["origin_in_source_image_before_trimming", "origin_in_source_image"],
                            unreal.Vector2D(
                                float(sprite_source_size.get("X", 0)), float(sprite_source_size.get("Y", 0))),
                            "trim origin")
                        set_sprite_property(
                            sprite, ["source_image_dimension_before_trimming", "source_image_dimension"],
                            unreal.Vector2D(
                                float(source_size.get("W", 0)), float(source_size.get("H", 0))),
                            "trim source dimension")
                        set_sprite_property(
                            sprite, ["rotated_in_source_image", "b_rotated_in_source_image"],
                            bool(frame.get("Rotated")), "rotated")
                        # 内容框（归一化 0..1）：UI 拿它设锚点，把这一格摆回原画布的位置。
                        #   left/top      = 裁边偏移 / 画布尺寸
                        #   right/bottom  = (裁边偏移 + 格子尺寸) / 画布尺寸
                        # 不裁边时偏移是 0、格子就是画布 → 自然退化成 (0,0,1,1)。
                        canvas_width = float(source_size.get("W") or 0)
                        canvas_height = float(source_size.get("H") or 0)
                        if gal_sprite_class is not None and canvas_width > 0 and canvas_height > 0:
                            content = frame.get("SpriteSourceSize") or rect
                            left = float(content.get("X") or 0) / canvas_width
                            top = float(content.get("Y") or 0) / canvas_height
                            right = left + float(rect.get("W") or 0) / canvas_width
                            bottom = top + float(rect.get("H") or 0) / canvas_height
                            set_sprite_property(
                                sprite, ["atlas_rect"],
                                unreal.Vector4(left, top, right, bottom), "atlas_rect")
                        # 精灵是**独立包**：不显式保存，离线 commandlet 退出后不落盘，
                        # 数据资产里就会挂着一批磁盘上不存在的资产。
                        if not save_asset_path_with_retry(sprite_path):
                            continue
                        sprites_confirmed += 1
                unreal.log("GalExcleTools atlas sprites confirmed: {}".format(sprites_confirmed))

            apply_lustration_atlas()

            lustration_info = manifest.get("LustrationInfo", {})
            write_progress("UpdateLustration", "正在更新立绘数据", 93)
            data_asset_path = lustration_info.get("DataAsset")
            map_property = lustration_info.get("MapProperty", "Infor")
            lustration_rows = lustration_info.get("Rows", [])
            should_update_lustration = lustration_info.get("ShouldUpdate", bool(lustration_rows))
            if data_asset_path and should_update_lustration:
                data_asset = unreal.EditorAssetLibrary.load_asset(data_asset_path)
                if data_asset:
                    existing_lustration_map = get_first_editor_property(data_asset, [map_property, map_property.lower(), "Infor", "infor"]) or {}
                    lustration_map = {}
                    for row in lustration_rows:
                        key = row.get("Key")
                        if not key:
                            continue
                        existing_item = get_map_value_by_string_key(existing_lustration_map, key)
                        lustration_map[str(key)] = build_lustration_struct(row, existing_item)
                    try:
                        data_asset.modify()
                    except Exception:
                        pass
                    if set_first_editor_property(data_asset, [map_property, map_property.lower(), "Infor", "infor"], lustration_map):
                        if save_loaded_asset_with_retry(data_asset, data_asset_path):
                            unreal.log("GalExcleTools updated lustration data asset: {} rows={}".format(data_asset_path, len(lustration_map)))
                            lustration_updated = True
                    else:
                        add_error("GalExcleTools could not set lustration map property '{}' on {}".format(map_property, data_asset_path))
                else:
                    add_error("GalExcleTools could not load lustration data asset: {}".format(data_asset_path))

            portraits_info = manifest.get("PortraitsInfo", {})
            write_progress("UpdatePortraits", "正在更新小预览数据", 94)
            portraits_data_asset_path = portraits_info.get("DataAsset")
            portraits_map_property = portraits_info.get("MapProperty", "Infor")
            portrait_rows = portraits_info.get("Rows", [])
            should_update_portraits = portraits_info.get("ShouldUpdate", bool(portrait_rows))
            if portraits_data_asset_path and should_update_portraits:
                portraits_data_asset = unreal.EditorAssetLibrary.load_asset(portraits_data_asset_path)
                if portraits_data_asset:
                    portraits_map = {}
                    for row in portrait_rows:
                        key = row.get("Key")
                        if not key:
                            continue
                        portraits_map[str(key)] = build_lustration_struct(row, None)
                    try:
                        portraits_data_asset.modify()
                    except Exception:
                        pass
                    if set_first_editor_property(portraits_data_asset, [portraits_map_property, portraits_map_property.lower(), "Infor", "infor"], portraits_map):
                        if save_loaded_asset_with_retry(portraits_data_asset, portraits_data_asset_path):
                            unreal.log("GalExcleTools updated portrait data asset: {} rows={}".format(portraits_data_asset_path, len(portraits_map)))
                            portraits_updated = True
                    else:
                        add_error("GalExcleTools could not set portrait map property '{}' on {}".format(portraits_map_property, portraits_data_asset_path))
                else:
                    add_error("GalExcleTools could not load portrait data asset: {}".format(portraits_data_asset_path))

            # ── 清理多余素材（**只在前面没出错时才做**）──────────────────
            #
            # 这些素材之所以"用不上了"，是因为前面几步把引用（变量列表、数据表）
            # 改指向了新的东西 —— **前提是改成功了**。
            # 要是写变量 / 写表失败了，那些引用**还指着这些素材**，
            # 这时候删掉就是"引用全丢"。
            #
            # 顺带说明：删除**范围**本身是对的 —— 素材文件夹里不能有别的，
            # 旧素材的引用一旦改掉就是垃圾，留着才乱。要防的是"没改成就删"，
            # 不是"删得太多"。
            pending_deletes = []
            for group in deletes:
                pending_deletes.extend(group.get("Assets", []) or [])
            pending_deletes.extend(legacy_assets_to_delete)

            if pending_deletes and errors:
                # 有失败项就不删：宁可留一堆旧素材（下次同步会再清一遍），
                # 也不要删掉还被引用着的东西 —— 后者不可逆。
                add_warning(
                    "GalExcleTools 跳过清理多余素材：本次有失败项（{} 条），"
                    "现在删可能删掉还被引用着的资产；待清理项共 {} 个。".format(
                        len(errors), len(pending_deletes)))
                pending_deletes = []

            # ⚠️ 把本轮刚导入的包路径从待删名单里摘掉，避免自己删掉自己刚写的东西；
            # 比较时统一按小写包路径。判据用 task_targets 里本轮真正导入的路径。
            just_written = set()
            for entry in task_targets:
                package = str(entry[1] or "").split(".")[0].lower()
                if package:
                    just_written.add(package)
            # 被这条安全过滤摘掉的路径。复扫时要为它们补一条 Ok=True 的记录：
            # C# 那边按"计划里的删除数"核对验证条数，少一条会把整次同步判成未完成。
            skipped_just_written_paths = []
            if just_written and pending_deletes:
                kept = []
                skipped_just_written = 0
                for asset_path in pending_deletes:
                    if str(asset_path).split(".")[0].lower() in just_written:
                        skipped_just_written += 1
                        skipped_just_written_paths.append(asset_path)
                        continue
                    kept.append(asset_path)
                if skipped_just_written:
                    add_warning(
                        "GalExcleTools 待清理里有 {} 个是这次刚导入的，已从删除名单里摘掉"
                        "（不然会自己删掉自己刚写的东西）。".format(skipped_just_written))
                pending_deletes = kept

            # ── 删除挪到脚本最后 ───────────────────────────────────────────
            #
            # 顺序：导入 → 写变量/表 → 保存 → 记录资产类型 → **才删文件**。
            # 只有"所有保存都做完之后再删"，才不会出现"刚删掉、某个脏包又被保存写回来"。
            #
            # 真正的删除在下面 [PURGE] 段。

            # ── 资产类型清单 ────────────────────────────────────────────
            # 把这次涉及到的资产**当时的类名**写下来，给"同步前检测"用。
            #
            # 光看文件认不出蓝图化的数据资产（它们报的类名是 Blueprint，不是 DataAsset），
            # 也认不出 PaperZD 那种细类名，所以类型要问 Unreal。
            write_progress("WriteAssetTypes", "正在记录资产类型", 96)
            type_paths = []
            for variable_request in manifest.get("Variables", []) or []:
                type_paths.append(variable_request.get("TargetAssetPath") or "")
            for section_key in ("LustrationInfo", "PortraitsInfo"):
                type_paths.append((manifest.get(section_key) or {}).get("DataAsset") or "")
            type_paths.append((manifest.get("VoiceMap") or {}).get("BlueprintAsset") or "")
            type_paths.append((manifest.get("StoryBranches") or {}).get("DataTable") or "")
            for entry in manifest.get("StoryTables", []) or []:
                type_paths.append(entry.get("TableAsset") or "")

            def describe_asset_class(object_path):
                # 返回类名（"Blueprint" / "WidgetBlueprint" / "DataTable"…）；
                # 读不到就返回空串 —— 空串在 C# 那边一律当"不判"，绝不判失败。
                try:
                    asset_data = unreal.EditorAssetLibrary.find_asset_data(object_path)
                    if not asset_data.is_valid:
                        return ""
                    class_path = asset_data.get_editor_property("asset_class_path")
                    # TopLevelAssetPath 在 5.1+ 有 asset_name；老版本只能从字符串里抠。
                    try:
                        value = class_path.get_editor_property("asset_name")
                    except Exception:
                        text = str(class_path)
                        marker = text.rfind('"')
                        start = text.rfind('"', 0, marker)
                        value = text[start + 1:marker] if start >= 0 and marker > start else text
                    # ⚠️ 必须把字面量 "None" 干掉。Python 里 get_editor_property 拿不到
                    # 某个字段时返回的是 None，而 str(None) 是 "None" —— 那个字符串
                    # 到了 C# 那边会被当成一个真实的类名，于是判成"类型不对"（假红）。
                    if value is None or str(value) in ("", "None"):
                        return ""
                    return str(value)
                except Exception as exc:
                    unreal.log_warning("GalExcleTools 读资产类型失败 {}：{}".format(object_path, exc))
                    return ""

            type_entries = []
            seen_type_paths = set()
            for object_path in type_paths:
                if not object_path or object_path in seen_type_paths:
                    continue
                seen_type_paths.add(object_path)
                type_entries.append({
                    "objectPath": object_path,
                    "assetClass": describe_asset_class(object_path)
                })

            if asset_types_path:
                try:
                    atomic_write_json(asset_types_path, type_entries)
                except Exception as exc:
                    # 写不了清单不影响同步本身 —— 检测那边会退回"不判类型"。
                    add_warning("GalExcleTools 写资产类型清单失败：{}".format(exc))

            # ── [PURGE] 清理多余素材：只删磁盘文件，放在所有保存之后 ──────────
            #
            # 位置是刻意的：导入 → 写设置 → 保存 → 记录类型 → **才删**。
            # 这一段之后到写结果之间**不能再有任何保存动作** —— 否则刚删掉的文件
            # 会被某个脏包保存时又写回来（那不是"复活机制"，就是"保存会写文件"）。
            #
            # 删除方式见 purge_extra_asset 的注释：不走 delete_asset（会全库扫描并崩编辑器）。
            #
            # 先把这次保存过的引用方资产在资产注册表里刷新一遍。
            # `purge_extra_asset` 判“还被谁引用”用的是注册表的依赖图，而不是重新序列化资产；
            # AllRoad / MusicPlayer 刚被改写并保存，注册表里可能还留着上一版的依赖（旧表）——
            # 旧表会被误判成仍被引用而跳过删除，所以先刷新这些引用方。
            refresh_files = []
            for saved_asset_path in saved_asset_paths:
                disk_file = asset_path_to_disk_file(saved_asset_path)
                if disk_file and os.path.exists(disk_file):
                    refresh_files.append(disk_file)
            if pending_deletes and refresh_files:
                try:
                    registry = unreal.AssetRegistryHelpers.get_asset_registry()
                    registry.scan_files_synchronous(refresh_files, True)
                    registry.wait_for_completion()
                    unreal.log("GalExcleTools refreshed asset registry for {} saved asset(s) before cleanup".format(
                        len(refresh_files)))
                except Exception as exc:
                    add_warning("GalExcleTools 刷新资产注册表失败（旧引用可能还在，清理会跳过）：{}".format(exc))

            write_progress("DeleteAssets", "正在清理虚幻中的多余素材", 97, 0, len(pending_deletes))
            still_present = []
            skipped_purges = []
            if pending_deletes:
                purge_roots = set()
                for delete_index, asset_path in enumerate(pending_deletes):
                    status = purge_extra_asset(asset_path)

                    package_dir = str(asset_path).split(".")[0].rsplit("/", 1)[0]
                    if package_dir:
                        purge_roots.add(package_dir)

                    # 以**磁盘**为准复核：动作说成功不算数，文件没了才算。
                    if status == "deleted" and not asset_file_exists(asset_path):
                        deleted_count += 1
                    elif status == "skipped":
                        skipped_purges.append(asset_path)
                    elif asset_file_exists(asset_path):
                        still_present.append(asset_path)

                    write_progress_throttled("DeleteAssets", "正在清理虚幻中的多余素材",
                                   97 + (1.0 * (delete_index + 1) / max(len(pending_deletes), 1)),
                                   delete_index + 1, len(pending_deletes))

                # 让注册表跟上磁盘：不然 does_asset_exist 还是 true、内容浏览器里
                # 会留一批"点开报错"的空条目，下次检测也会把它们当成还在。
                if purge_roots:
                    try:
                        unreal.AssetRegistryHelpers.get_asset_registry().scan_paths_synchronous(
                            sorted(purge_roots), True)
                        unreal.log("GalExcleTools asset registry rescanned: {}".format(sorted(purge_roots)))
                    except Exception as exc:
                        add_warning(
                            "GalExcleTools 清理后重扫资产注册表失败（重启编辑器即可恢复一致）：{}".format(exc))

                if skipped_purges:
                    add_warning("GalExcleTools 有 {} 个多余素材仍被引用或编辑器占用着，本次没删（下次同步会再试）：{}".format(
                        len(skipped_purges), "；".join(skipped_purges[:5])))

                if still_present:
                    add_warning("GalExcleTools 有 {} 个多余素材删不掉（可能被占用或没有写权限），"
                                "共 {} 个待删：{}".format(
                                    len(still_present), len(pending_deletes),
                                    "；".join(still_present[:5])))

            # ── 执行后复扫验证 ──────────────────────────────────────────
            # 光靠计数判断不了"同步成功"：计数能对上、内容却可能不对。
            # 所以执行完**再扫一遍实际状态**，逐项核对计划里的每一条 ——
            # 该在的在不在、该没的是不是真没了。
            # 核对不过就拒绝写入成功状态（errors 非空 → Success=false）。
            write_progress("Verify", "正在复扫验证同步结果", 99)
            for task_index, (display_name, package_path) in enumerate(task_targets):
                disk_file = asset_path_to_disk_file(package_path)
                disk_present = bool(disk_file) and os.path.exists(disk_file)
                save_ok = movies_save_ok if (
                    package_path == "/Game/Movies" or package_path.startswith("/Game/Movies/")) else target_save_ok
                import_reported = task_index < len(task_import_reported) and task_import_reported[task_index]
                present = disk_present and save_ok and import_reported
                # ObjectPath 与 C# 的 SourceHashes 用同一口径（包路径 + .资产名）：
                # C# 拿复扫失败的路径从状态里剔除，写成短包名会永远对不上。
                object_path = "{}.{}".format(package_path, package_path.rsplit("/", 1)[-1])
                verification.append({
                    "DisplayName": display_name,
                    "ObjectPath": object_path,
                    "ExpectPresent": True,
                    "Present": present,
                    "Ok": present
                })
                if not present:
                    add_error(
                        "GalExcleTools 复扫验证未通过：{} 没有确认写入磁盘（导入结果 {}，保存 {}，磁盘文件 {}）".format(
                            display_name, import_reported, save_ok, disk_file))

            for asset_path in pending_deletes:
                if asset_path in skipped_purges:
                    # 被引用着、这次**主动没删**的：不是失败，别在这里判红。
                    # 但**必须留一条 Ok=True 的记录** —— C# 按"计划里的删除数"核对
                    # 验证条数，少一条就会把整次同步判成"未完整完成"。
                    # 约定是 skipped 不参与判定，但验证条数仍要计入，供 C# 对账。
                    still_there = asset_file_exists(asset_path)
                    verification.append({
                        "DisplayName": "跳过清理 {}".format(asset_path.rsplit("/", 1)[-1]),
                        "ObjectPath": asset_path,
                        "ExpectPresent": True,
                        "Present": still_there,
                        "Ok": True
                    })
                    continue

                # **以磁盘为准**：does_asset_exist 查的是资产注册表，而删除这件事上
                # 注册表、动作返回值、磁盘三方口径并不一致（见 asset_path_to_disk_file
                # 那段注释）。文件没了才算删掉 —— 而删文件这件事上面那一步已经做过了。
                still_there = asset_file_exists(asset_path)
                verification.append({
                    "DisplayName": "清理 {}".format(asset_path.rsplit("/", 1)[-1]),
                    "ObjectPath": asset_path,
                    "ExpectPresent": False,
                    "Present": still_there,
                    "Ok": not still_there
                })
                if still_there:
                    add_error("GalExcleTools 复扫验证未通过：{} 删除后文件仍在磁盘上".format(asset_path))

            # 这次刚导入、因而从清理名单里摘掉的：它们在导入阶段已经有一条验证记录，
            # 但 C# 的"计划验证条数"把删除组里的它们也算了一份 —— 这里补一条 Ok=True
            # 的"跳过清理"记录，把条数补齐，别让安全过滤变成假失败。
            for asset_path in skipped_just_written_paths:
                verification.append({
                    "DisplayName": "跳过清理（本次刚导入） {}".format(asset_path.rsplit("/", 1)[-1]),
                    "ObjectPath": asset_path,
                    "ExpectPresent": True,
                    "Present": asset_file_exists(asset_path),
                    "Ok": True
                })

            # 改名：旧路径必须没了、新路径必须在了 —— 两条都要查，
            # 只查一条的话"改到一半"（旧没了新也没有）会被当成功。
            for rename_display, rename_source, rename_target in renamed_packages:
                source_still_there = bool(unreal.EditorAssetLibrary.does_asset_exist(rename_source))
                target_present = bool(unreal.EditorAssetLibrary.does_asset_exist(rename_target))
                verification.append({
                    "DisplayName": "改名 {}".format(rename_display),
                    "ObjectPath": "{}.{}".format(rename_target, rename_target.rsplit("/", 1)[-1]),
                    "ExpectPresent": True,
                    "Present": target_present and not source_still_there,
                    "Ok": target_present and not source_still_there
                })
                if not (target_present and not source_still_there):
                    add_error("GalExcleTools 复扫验证未通过：改名 {} 之后旧路径 {} 或新路径 {} 不对".format(
                        rename_display, rename_source, rename_target))

            failed_verifications = [item for item in verification if not item["Ok"]]
            unreal.log("GalExcleTools verification: {} item(s), {} failed".format(
                len(verification), len(failed_verifications)))

            # 复扫之后把逐项结果补进导入明细：VerifiedOk 反映最终是否落盘并存在。
            write_import_details(True)
            write_result(True)
            write_progress("Completed", "Unreal 同步已完成" if not errors else "Unreal 同步完成，但存在失败项", 100)
            unreal.log("GalExcleTools sync finished. Imported task count: {}, deleted extra asset count: {}".format(len(tasks), deleted_count))
            """;

        AtomicFileWriter.WriteAllText(scriptPath, script);
    }
}
