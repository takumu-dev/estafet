"""The version of the product. All programs in the repository have the same version."""

from importlib.metadata import version


def product_version() -> str:
    """Return the version as text, for example "0.1.0"."""
    return version("estafet-common")
