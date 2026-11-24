"""Запускает каждый e2e-сценарий отдельно после сброса. Аргумент — адрес API. Сбрасывает демо-данные."""
import sys,runpy,importlib.util,traceback
sys.argv=['x',(sys.argv[1] if len(sys.argv)>1 else 'http://localhost:8188')]
for n in sys.stdin.read().split():
    spec=importlib.util.spec_from_file_location('e2e','scripts/e2e_smoke.py'); m=importlib.util.module_from_spec(spec); spec.loader.exec_module(m)
    import io,contextlib
    b=io.StringIO()
    m.call("POST","/demo/reset")
    try:
        with contextlib.redirect_stdout(b): getattr(m,n)()
        print(f"{n}: ok отдельно")
    except BaseException as e: print(f"{n}: УПАЛ отдельно — {type(e).__name__}: {str(e)[:170]}")
