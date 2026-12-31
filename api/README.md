# API definitions

This folder contains the definition of each API in Estafet. The programs and
their tests use these files, and no program has its own copy.

Rules:

- Each API has one folder, for example `api/<device>/`.
- Use the standard format for the type of API: OpenAPI for REST, `.proto` for
  gRPC and for Gazebo topics, `.action` for ROS 2, WSDL for SOAP, and a GraphQL schema for GraphQL.
  For an API that has no such format, write a Markdown file with all messages,
  registers or commands.
- Change the definition first, and then the program. Both changes are in the
  same pull request.
- Generate code from the definition when a good generator exists. Do not commit
  the generated code.
- A change that can break a program that uses the API is a breaking change. See
  [versions](../docs/versioning.md).
