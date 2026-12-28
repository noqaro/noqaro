(namespace_definition name: (_) @name) @symbol.namespace
(class_specifier name: (type_identifier) @name) @symbol.class
(struct_specifier name: (type_identifier) @name) @symbol.struct
(enum_specifier name: (type_identifier) @name) @symbol.enum
(function_definition declarator: (function_declarator declarator: (identifier) @name)) @symbol.function
(function_definition declarator: (function_declarator declarator: (field_identifier) @name)) @symbol.method
