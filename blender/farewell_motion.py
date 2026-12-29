"""Farewell: bake additive pose channels with Blender F-curves."""
import bpy, re
from pathlib import Path
from mathutils import Quaternion
root = Path(__file__).resolve().parents[1]
clips = root/'blender/export/anim/ExportedProject/Assets/AnimationClip'
states = ['Idle','Move','Dodge','Attack','Victory']
references = {
    'Ruby':'Idle_4 Run_21 DodgeLand_0 HeavyCombo00_0 Taunt_9',
    'Weiss':'Idle_10 Run_12 DodgeLand ComboLand00_0 Taunt_0',
    'Blake':'Idle_5 Run_18 DodgeLand_5 ComboLand00_3 Taunt_5',
    'Yang':'Idle_12 Run_13 DodgeLand_2 ComboLand00_2 Taunt_6'}
peaks = {s:[] for s in states}
for actor, names in references.items():
    for state, name in zip(states,names.split()):
        data = (clips/(name+'.anim')).read_text().split('m_PositionCurves:')[0]
        paths = re.findall(r'path: (.*)',data)
        assert all(any(p.endswith(' '+slot) for p in paths) for slot in
                   ['Spine1','Head','L Hand','R Hand','L UpperArm','R UpperArm']), name
        curve = next(c for c in data.split('- curve:') if re.search(r'path: .* Spine1$',c,re.M))
        rotations = [Quaternion((float(w),float(x),float(y),float(z))) for x,y,z,w in
                     re.findall(r'value: \{x: (.*?), y: (.*?), z: (.*?), w: (.*?)\}',curve)]
        times = list(map(float,re.findall(r'- time: (.*)',curve)))
        peak = min(range(len(rotations)),key=lambda i:abs(rotations[0].dot(rotations[i])))
        peaks[state].append(times[peak]/times[-1] if times[-1] else .5)
        print(actor,name,times[-1],peaks[state][-1])
# chest pitch, chest twist, head roll, left/right upper arm lift, elbow flex
profiles = {
'Hatsune_Miku': [(-4,9,14,28,12,22),(7,-9,-10,24,14,18),(16,20,-16,35,8,32),(-6,-17,12,25,0,24),(-9,16,18,78,48,36)],
'Kasane_Teto': [(6,-14,-12,12,34,42),(13,16,9,12,30,38),(22,-18,14,9,32,48),(9,21,-13,16,0,41),(5,-20,-17,35,80,55)],
'Riven_Dawnbringer': [(7,18,-5,11,4,31),(16,12,-4,-12,6,25),(25,24,-9,-14,6,36),(12,-24,-7,19,0,33),(-12,23,5,18,55,14)],
'Labubu_Red_Bull': [(9,-8,25,24,24,17),(14,-10,21,32,32,26),(26,8,-25,42,42,39),(15,12,22,30,0,28),(-14,-9,28,68,68,20)],
'Tung_Tung_Tung_Sahur': [(4,19,-14,15,21,32),(10,22,-15,21,12,32),(18,-27,13,26,14,42),(9,28,-16,15,0,45),(-8,29,-14,52,24,46)],
'Tung_Tung_Tung_Sahur_Angelical': [(-9,4,6,35,35,5),(-4,6,4,42,42,8),(8,16,-10,54,54,12),(-13,-12,8,40,0,11),(-18,4,7,82,82,6)]}
for index,(skin,poses) in enumerate(profiles.items()):
    lines = ['# Farewell | pitch twist roll left right elbow']
    for state,pose in zip(states,poses):
        action=bpy.data.actions.new(skin+' '+state)
        slot=action.slots.new('OBJECT','Motion')
        bag=action.layers.new('Pose').strips.new(type='KEYFRAME').channelbag(slot,ensure=True)
        accent=max(.28,min(.72,sum(peaks[state])/4))
        rhythm=[.38,.21,.54,.31,.25,.62][index]
        for i,angle in enumerate(pose):
            curve=bag.fcurves.new(data_path='pose',index=i)
            base=angle*(.65 if i in (0,3,4,5) else -.55)
            keys=[(0,base),(rhythm,angle),(.78,base*.65),(1,base)]
            if state=='Move':
                other=pose[4] if i==3 else pose[3] if i==4 else -angle if i in (1,2) else angle*.5
                keys=[(0,other),(.25,angle),(.5,other),(.75,angle),(1,other)] if index==4 else [(0,other),(.5,angle),(1,other)]
            if state in ('Attack','Dodge','Victory'):
                keys=[(0,0),(accent*.44,-angle*.28),(accent,angle),(.86,angle*.55),(1,0)]
            for t,v in keys:
                k=curve.keyframe_points.insert(t*32,v)
                k.handle_left_type=k.handle_right_type='AUTO_CLAMPED'
            curve.update()
        lines.append(state+'='+'|'.join(','.join(f'{c.evaluate(t):.2f}' for c in bag.fcurves) for t in range(0,33,2)))
    out=root/'pacote'/'Skins'/skin
    out.mkdir(parents=True,exist_ok=True)
    (out/'anims.ini').write_text('\n'.join(lines)+'\n')

