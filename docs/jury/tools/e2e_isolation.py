"""Запускает каждый e2e-сценарий отдельно после сброса. Аргумент — адрес API. Сбрасывает демо-данные."""
import sys, subprocess, traceback, types
sys.argv=['x',(sys.argv[1] if len(sys.argv)>1 else 'http://localhost:8188')]
baseline = subprocess.check_output(["git", "show", "e4bb816:scripts/e2e_smoke.py"], text=True)
for n in sys.stdin.read().split():
    m = types.ModuleType('historical_e2e')
    m.__file__ = 'scripts/e2e_smoke.py'
    exec(compile(baseline, m.__file__, 'exec'), m.__dict__)
    import io,contextlib
    b=io.StringIO()
    m.call("POST","/demo/reset")
    try:
        with contextlib.redirect_stdout(b): getattr(m,n)()
        print(f"{n}: ok отдельно")
    except BaseException as e: print(f"{n}: УПАЛ отдельно — {type(e).__name__}: {str(e)[:170]}")
