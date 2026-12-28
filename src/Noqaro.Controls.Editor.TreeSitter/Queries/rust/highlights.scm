[
  (line_comment)
  (block_comment)
] @comment

[
  (string_literal)
  (raw_string_literal)
  (char_literal)
] @string

[
  (integer_literal)
  (float_literal)
] @number

(boolean_literal) @boolean
(primitive_type) @type.builtin
(type_identifier) @type
(field_identifier) @property
(lifetime) @attribute
(attribute_item) @attribute
(inner_attribute_item) @attribute
(self) @variable.builtin
(mutable_specifier) @keyword
(crate) @keyword
(super) @keyword

(function_item name: (identifier) @function)
(function_signature_item name: (identifier) @function)
(call_expression function: (identifier) @function)
(call_expression function: (field_expression field: (field_identifier) @function.method))
(macro_invocation macro: (identifier) @function)

[
  "if"
  "else"
  "match"
  "for"
  "while"
  "loop"
  "return"
  "break"
  "continue"
  "await"
] @keyword.control

[
  "fn"
  "let"
  "const"
  "static"
  "struct"
  "enum"
  "trait"
  "impl"
  "type"
  "mod"
  "use"
  "pub"
  "as"
  "in"
  "where"
  "async"
  "unsafe"
  "extern"
  "move"
  "ref"
  "dyn"
] @keyword
