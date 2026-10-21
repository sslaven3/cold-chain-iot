from truck_sim.thermal import CargoThermalModel, ThermalParams


def test_cargo_lags_ambient_and_converges() -> None:
    model = CargoThermalModel(4.0, ThermalParams(tau_min=60.0))
    after_one_tau = model.step(3600, ambient_c=30.0, solar_load=0.0)
    # one time constant covers ~63% of the gap
    assert 4.0 + 0.60 * 26 < after_one_tau < 4.0 + 0.66 * 26
    for _ in range(20):
        model.step(3600, ambient_c=30.0, solar_load=0.0)
    assert abs(model.temp_c - 30.0) < 0.01


def test_parked_in_sun_heats_above_ambient() -> None:
    model = CargoThermalModel(25.0)
    for _ in range(48):
        model.step(600, ambient_c=27.0, solar_load=1.0, parked=True)
    # The proxy-vs-sensor story: ambient below 29.4 C, cargo above it.
    assert model.temp_c > 29.4
