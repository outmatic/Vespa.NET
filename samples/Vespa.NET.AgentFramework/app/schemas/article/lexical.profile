rank-profile lexical {
    inputs { query(title_weight) double: 1 }
    function lexical_score() { expression: query(title_weight) * bm25(title) + bm25(body) }
    first-phase { expression: lexical_score }
    match-features: lexical_score
}
