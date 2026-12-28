(comment) @comment
[
  (string_literal)
  (raw_string_literal)
  (system_lib_string)
  (char_literal)
] @string
(number_literal) @number
[
  (true)
  (false)
] @boolean
"nullptr" @constant.builtin

(primitive_type) @type.builtin
(auto) @keyword
(type_identifier) @type
(namespace_identifier) @namespace
(field_identifier) @property

(function_declarator declarator: (identifier) @function)
(function_declarator declarator: (field_identifier) @function.method)
(call_expression function: (identifier) @function)
(preproc_include) @keyword

[
  "if"
  "else"
  "switch"
  "case"
  "default"
  "for"
  "while"
  "do"
  "return"
  "break"
  "continue"
  "goto"
  "try"
  "catch"
  "throw"
] @keyword.control

[
  "namespace"
  "using"
  "class"
  "struct"
  "enum"
  "union"
  "template"
  "typename"
  "public"
  "private"
  "protected"
  "virtual"
  "override"
  "final"
  "static"
  "extern"
  "const"
  "constexpr"
  "new"
  "delete"
] @keyword
