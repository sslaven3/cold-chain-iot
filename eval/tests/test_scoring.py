from coldchain_eval.metrics import lost_readings_pct, recall
from coldchain_eval.modes import matrix
from coldchain_eval.proxy_vs_sensor import seng564_proxy_verdict


def test_matrix_covers_every_mode_and_outage() -> None:
    runs = matrix()
    assert {r.mode for r in runs} == {"A", "B", "B2"}
    assert {r.outage_min for r in runs} == {1, 5, 15, 60}


def test_lost_readings() -> None:
    assert lost_readings_pct(1000, 1000) == 0.0
    assert lost_readings_pct(1000, 900) == 10.0


def test_recall_with_nothing_to_detect() -> None:
    assert recall(0, 0) == 1.0


def test_seng564_rule() -> None:
    assert seng564_proxy_verdict([30.0], [10.0]) == "Heat Risk"
    assert seng564_proxy_verdict([20.0], [-1.0]) == "Freeze Risk"
    assert seng564_proxy_verdict([25.0], [10.0]) == "Not Flagged"
    # never a false "safe"
    assert seng564_proxy_verdict([], []) == "Incomplete / Unable to Verify"
