"""The GraphQL API of the editor. The file api/factory-editor/schema.graphql defines it."""

import re
from collections.abc import Mapping
from pathlib import Path
from typing import Any

from graphql import GraphQLResolveInfo, build_schema, graphql_sync

from estafet_launcher.editor.factory_editor import (
    FactoryCheck,
    FactoryEditor,
    FactorySummary,
    OpenFactory,
    SaveResult,
)

_CAPITAL = re.compile(r"(?=[A-Z])")


class _Operations:
    """The functions of the API. Their arguments have the names of the API."""

    def __init__(self, editor: FactoryEditor) -> None:
        self._editor = editor

    def factories(self, _: GraphQLResolveInfo[Any]) -> list[FactorySummary]:
        return self._editor.factories()

    def factory(self, _: GraphQLResolveInfo[Any], *, name: str) -> OpenFactory | None:
        return self._editor.open(name)

    def check_factory(self, _: GraphQLResolveInfo[Any], *, factory: object) -> FactoryCheck:
        return self._editor.check(factory)

    def products(self, _: GraphQLResolveInfo[Any]) -> list[dict[str, str | None]]:
        return [
            {
                "kind": product.kind.replace(" ", "_").upper(),
                "vendor": product.vendor,
                "model": product.model,
                "plugin": product.plugin,
                "type": product.type,
                "address": product.address,
            }
            for product in self._editor.products()
        ]

    def save_factory(
        self,
        _: GraphQLResolveInfo[Any],
        *,
        name: str,
        factory: object,
        isNew: bool,  # noqa: N803 - see the class
    ) -> SaveResult:
        return self._editor.save(name, factory, is_new=isNew)


def _field(source: object, info: GraphQLResolveInfo[Any], **arguments: object) -> object:
    """Return a field of an object. In Python, isReadOnly has the name is_read_only."""
    if isinstance(source, dict):
        return source[info.field_name]
    value: Any = getattr(source, _CAPITAL.sub("_", info.field_name).lower())
    return value(info, **arguments) if callable(value) else value


class GraphQLApi:
    """Answers the requests of the web page."""

    def __init__(self, editor: FactoryEditor, api_folder: Path) -> None:
        """Read the definition of the API."""
        definition = api_folder / "factory-editor/schema.graphql"
        self._schema = build_schema(definition.read_text(encoding="utf-8"))
        self._operations = _Operations(editor)

    def answer(self, query: str, variables: Mapping[str, object] | None) -> dict[str, Any]:
        """Do the operation, and return the answer in the form of JSON."""
        result = graphql_sync(
            self._schema,
            query,
            root_value=self._operations,
            variable_values=dict(variables) if variables is not None else None,
            field_resolver=_field,
        )
        answer: dict[str, Any] = dict(result.formatted)
        return answer
