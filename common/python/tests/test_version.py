from pathlib import Path

from estafet_common import product_version

REPOSITORY = Path(__file__).parents[3]


def test_the_version_is_the_text_of_the_version_file() -> None:
    expected = (REPOSITORY / "VERSION").read_text(encoding="utf-8").strip()

    assert product_version() == expected
