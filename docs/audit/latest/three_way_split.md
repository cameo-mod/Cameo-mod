# audit_three_way_split — 188 weapons with MORE THAN ONE main warhead

_The `intentional_composites` exemption was DELETED 2026-09-06 (DESIGN §11b.1). Nothing is subtracted — every stack is debt._

   2360  correct — exactly one main warhead
    469  none — utility / effect-only weapons
    188  RAW STACKS — structural inventory
    188  STACKS — all debt under §11b.1

  mains  weapons
      2    121
      3     46
      4      9
      6      1
      7     10
      8      1

54 distinct stacked combinations; the 20 most common:

| count | combination |
|---|---|
| 36 | 1Dam + 2Sec |
| 13 | 1Dam + Concussion_Medium + Demolition_Heavy |
| 10 | Demolition_Light + MissileAP_Heavy + RA2SCUDMissileAP_Heavy_NoWall |
| 9 | 10Dam_areanuke3 + 11Dam_areanuke3 + 1Dam_impact + 4Dam_areanuke1 + 7Dam_areanuke2 + 8Dam_areanuke2 + Damage |
| 9 | 1Dam + Clear |
| 7 | 1Dam + Stock_Primary |
| 7 | 1Dam + Bullet_Light |
| 6 | Nuclear_Super + Tesla_Super |
| 6 | 1Dam + Demolition_Light |
| 6 | 1Dam + 2Clear + 2Sec |
| 5 | 1Dam + MissileAP_Heavy |
| 4 | 1Dam + MissileHE_Heavy |
| 4 | 1Dam + 2Dam |
| 4 | 1Dam + 2Clear |
| 3 | 1Dam + Flame_Medium |
| 3 | 1Dam + Demolition_Heavy_Flat |
| 3 | 1Dam + Demolition_Heavy + Flame_Heavy |
| 3 | IonCannon + Tesla_Super |
| 3 | Demolition_Light + MissileAP_Heavy + MissileChem_Heavy + RA2SCUDMissileAP_Heavy_NoWall |
| 3 | 1Dam + CollapseTargetCompatibility1 + MissileAP_Medium |

WARN raw 188/322; (cross-check audit_weapon_shape W5)
Lower `RAW_SPLIT_BASELINE` as weapons are collapsed; never raise it. W5 also resolves inheritance, but includes zero/healing/ally-only flat nodes and has narrower type/name rules. Use audit_weapon_shape.py --compare-split for the exact set difference; neither count is subtracted or reclassified.
