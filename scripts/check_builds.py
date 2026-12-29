"""Audit both Release builds without loading the game assemblies."""
from pathlib import Path
import sys
import re

base = Path(__file__).resolve().parents[1]
out = base / 'artifacts' / 'Phase2'
def binary(arg, variant):
    return (Path(sys.argv[arg]) if len(sys.argv)>arg else out/variant/'AuraHud.dll').read_bytes()

player = binary(1, 'false')
tools = binary(2, 'true')
source = '\n'.join(p.read_text(encoding='utf8') for p in (base/'src').rglob('*.cs'))
guards = ['SimulateRaid','DrawTransport','ExportPlanner','CheckGauges','DrawDictionaryExport',
          'PreviewSamurai','RequestSamuraiDiagnostics','DrawSamuraiDiagnostics','SamuraiSheetRows',
          'DrawPvpTools','PreviewPvp','ExportPvpSkills']
for method in guards:
    marker = method.encode() + b'\0'
    assert marker in tools and marker not in player, method
    assert re.search(r'\b'+method+r'\([^{}\n]*\)\s*{\s*if \(!(?:LocalAccess\.Active|CanSimulate)\b', source), method
for method in ('RaidReplay','DrawVersion','CancelPlannerExport','get_PvpExportPath','StopPvpPreview','get_DenPreviewWorld'):
    marker = method.encode() + b'\0'
    assert marker in tools and marker not in player, method
for label in ('主城模拟','模拟压掉','实时诊断','自检职业量谱成员','导出排轴技能字典','模拟时忽略职业过滤','local-access.hash',
              'pvp-skills.json','导出 PvP 技能与状态','规则预览与客户端数据','预览 HUD 6 秒','在狼狱停船场可预览自身人物高亮'):
    marker = label.encode('utf-16-le')
    assert marker in tools and marker not in player, label
for name in ('PlannerAction','DrawCalloutImport','DrawRaidLog','DrawPvpSettings','SamplePvp','DrawPvp','DrawCoordinatedAlerts','DrawHighlight','DrawDefenseBar'):
    assert all(name.encode()+b'\0' in x for x in (player,tools)), name
assert all(b'DrawRing\0' not in x for x in (player,tools))
assert 'HelpMessage = LocalAccess.Help' in source
print('PASS player/maintenance binary separation, runtime guards and everyday features')
