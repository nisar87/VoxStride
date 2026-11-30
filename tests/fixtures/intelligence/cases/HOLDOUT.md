# Holdout variants

Final-evaluation (U11) variants are **not** stored in this repository. A plan, tool output or learned workflow must
never be able to read them. They are generated at evaluation time by a reviewer who has not seen the
implementation, from the case IDs reserved below, with a new random seed. After any tuning on a holdout result, a
new holdout set is created.

Reserved for holdout: every B01-B48 and A01-A16 case at `variant.10` and above.
