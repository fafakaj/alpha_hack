"""Агентский канал глазами клиента. Действия самого агента добавит кабинет агента (J8): до него вход и методы агента отвечают 501."""
import pytest

pytestmark = pytest.mark.api


def test_anonymous_opens_agent_methods_is_401(anonymous):
    anonymous.get("/agent/applications", expect=401)


def test_client_opens_agent_methods_is_403(coffee):
    coffee.get("/agent/applications", expect=403)


def test_new_client_has_no_agent_access(coffee):
    assert coffee.get(f"{coffee.base}/mandates") == []


def test_client_confirms_unknown_access_is_404(coffee):
    coffee.post(f"{coffee.base}/mandates/00000000-0000-0000-0000-000000000001/confirm", expect=404)
