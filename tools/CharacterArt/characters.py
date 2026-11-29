"""The six VoxStride characters. Ids must match CompanionCharacters.cs (saved settings use them)."""
from art import Look

NOVA = Look(id='nova', name='Nova')

AYAAN = Look(
    id='ayaan', name='Ayaan',
    skin=('#F6D4B6', '#E2B08C', '#B47A58'), skin_line='#9A6248', lip=('#C47C74', '#A85E58', '#6E3A34'), blush='#E8907A',
    iris=('#E7C9A2', '#9A6A3E', '#5A3A1E', '#2A1A0C'), lash='#1A1412', brow='#1E1A18', brow_shape='thick',
    hair=('#4A423E', '#221E1C', '#0C0A09'), hair_shine='#BFB6B0',
    cloth=('#38BFAE', '#1C857A', '#0E4A44'), accent=('#FFD98A', '#38BFAE'),
    face='strong', hair_style='crop', outfit='cardigan', accessory='classic', extras=['glasses', 'stubble'], lashes=False)

ZARA = Look(
    id='zara', name='Zara',
    skin=('#FFEADC', '#F8CFB4', '#DCA184'), skin_line='#B8766A', lip=('#F07A8A', '#D04E68', '#8E2E44'), blush='#FF8A9A',
    iris=('#D6F5C8', '#5FB06A', '#2E6E3A', '#123A1C'), lash='#3A1A10', brow='#6A3418', brow_shape='arched',
    hair=('#D98858', '#9A4A26', '#4E2412'), hair_shine='#FFD6B8',
    cloth=('#FF9A8C', '#E8607E', '#A23258'), accent=('#FFE38A', '#FF7AB0'),
    metal=('#FFF6F8', '#E7C3CC', '#FFF0F3', '#A97E8A'),
    face='heart', hair_style='bun', outfit='blouse', accessory='studio', extras=['freckles'])

KAI = Look(
    id='kai', name='Kai',
    skin=('#FFE6D2', '#F6C9A8', '#D69C78'), skin_line='#B07458', lip=('#D9787A', '#BC5A60', '#7E363C'), blush='#FF9A8A',
    iris=('#CFE6FF', '#4F8FE8', '#1E4FA8', '#0C2458'), lash='#2A160C', brow='#B8501A', brow_shape='thick',
    hair=('#FFC06A', '#F07A1E', '#A8420C'), hair_shine='#FFE7B8',
    cloth=('#46D886', '#21A05C', '#0F5A34'), accent=('#C4FF5C', '#2DE2C4'),
    metal=('#F2FFF8', '#9FC8B4', '#E2FFF0', '#4C6E60'),
    face='soft', hair_style='spiky', outfit='hoodie', accessory='studio', lashes=False)

SAGE = Look(
    id='sage', name='Sage',
    skin=('#FFF1E8', '#F7D9C8', '#D9AE98'), skin_line='#B88A7A', lip=('#D88A98', '#B86A80', '#7E4256'), blush='#F2A0B4',
    iris=('#EDE2FF', '#9A86D8', '#5A4AA0', '#2A2258'), lash='#3A3450', brow='#9A9CB4', brow_shape='soft',
    hair=('#FFFFFF', '#CDD1E0', '#7E8399'), hair_shine='#FFFFFF',
    cloth=('#56669E', '#2E3A6A', '#161D3A'), accent=('#D2C2FF', '#8FD3FF'),
    face='oval', hair_style='long', outfit='coat', accessory='earpiece')

REHAN = Look(
    id='rehan', name='Rehan',
    skin=('#EBBF98', '#CE946C', '#9A6444'), skin_line='#7E4E36', lip=('#B8706A', '#9A5650', '#5E302C'), blush='#D4846C',
    iris=('#D8B48A', '#7A4E2A', '#4A2C14', '#1E1208'), lash='#120C08', brow='#16120F', brow_shape='thick',
    hair=('#3E342E', '#1C1714', '#0A0807'), hair_shine='#A89A90',
    cloth=('#B04458', '#7E2638', '#46121E'), accent=('#F4C86E', '#E08A3C'),
    metal=('#FFF8EC', '#CDB48C', '#FFF1D8', '#7E6440'),
    face='strong', hair_style='crop', outfit='kurta', accessory='classic', extras=['beard'], lashes=False)

ALL = [NOVA, AYAAN, ZARA, KAI, SAGE, REHAN]
